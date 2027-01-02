using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Proteus.Services;
using Proteus.Services.ShowAccessories;
using Xunit;

namespace Proteus.Tests;

/// <summary>"Show necklaces and bracelets" as the walk runs it, on a mod folder and a made-up game table.</summary>
public class ShowAccessoriesStageTests
{
    private const int Set = ShowAccessoriesKit.Set, HidingGloves = 20, HidingHat = 21;
    private const ulong ShowsAll = 0x3fe00070603f00;

    /// <summary>The game's table: everything shows, but for the chest piece under test and one pair of gloves and one hat.</summary>
    private static byte[] Table(ulong body = ShowAccessoriesKit.Vanilla)
    {
        var t = new byte[64 * 160 * 8];
        void Put(int set, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(t.AsSpan(set * 8), v);
        for (int i = 1; i < 64 * 160; i++) Put(i, ShowsAll);
        Put(0, ulong.MaxValue);   // every block present
        Put(Set, (ShowsAll & ~EqpVisibility.BodyMask) | body);
        Put(HidingGloves, ShowsAll & ~(0x10ul << 24));
        Put(HidingHat, ShowsAll & ~(0x20ul << 40));
        return t;
    }

    /// <summary>Penumbra's metadata blob with these Body overrides.</summary>
    private static string Blob(params (int Set, ulong Entry)[] eqp)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, true))
        using (var w = new BinaryWriter(gz))
        {
            w.Write((byte)1);
            w.Write("META0001"u8);
            w.Write(0);
            w.Write(eqp.Length);
            foreach (var (set, entry) in eqp)
            {
                w.Write((ushort)set);
                w.Write(EqpVisibility.SlotBody);
                w.Write((byte)0);
                w.Write(entry);
            }
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    private sealed class FakeIo : ShowAccessoriesStage.IIo
    {
        internal byte[]? Game = Table();
        internal bool? Necklace = true, Bracelets = false;
        internal int TableReads, HolderReads;
        public byte[]? GameTable() { TableReads++; return Game; }
        public IReadOnlyDictionary<string, bool?> Held()
        {
            HolderReads++;
            return new Dictionary<string, bool?> { ["nek"] = Necklace, ["wrs"] = Bracelets };
        }
    }

    private sealed class Scene : IDisposable
    {
        internal readonly ShowAccessoriesKit Kit;
        internal readonly FakeIo Io = new();
        internal readonly ShowAccessoriesStage Stage;
        internal string? MetaBlob = Blob();
        internal int BlobReads;
        internal HashSet<string> Loaded = new(StringComparer.OrdinalIgnoreCase);
        internal int Gloves, Hat;
        internal string? Managed, Resolved;
        internal bool Pack, NoTop;
        internal long NowMs = 1000;

        internal Scene(string? manifest = null)
        {
            Kit = new ShowAccessoriesKit(manifest ?? ShowAccessoriesKit.Manifest(""));
            Resolved = Path.Combine(Kit.Root, "top.mdl");
            File.WriteAllText(Resolved, "");
            Stage = new ShowAccessoriesStage(Io, null, () => NowMs);
        }

        internal ShowAccessoriesStage.Inputs Inputs => new(Kit.Mods, Managed, _ => Pack,
            NoTop ? null : new(Set, "e0330 Body", ShowAccessoriesKit.TopPath, Resolved), Hat, Gloves, Loaded,
            () => { BlobReads++; return MetaBlob; });

        internal ShowAccessoriesStage.Outcome Walk(bool autoRedraw = true, Func<bool>? mayWrite = null)
            => Stage.Run(Inputs, mayWrite ?? (() => true), false, autoRedraw);
        internal ShowAccessoriesStage.Outcome ShowNow() => Stage.Run(Inputs, () => true, true, false);
        internal ShowAccessoriesStage.Outcome Undo(bool decline = true) => Stage.Undo(Inputs, decline, () => true);

        /// <summary>Penumbra has read the mod's edit.</summary>
        internal void Served(ulong entry = ShowAccessoriesKit.ShowsBoth) => MetaBlob = Blob((Set, entry));

        internal string[] Reasons(ShowAccessoriesStage.Outcome o) => o.Left.Select(l => l.Reason).Distinct().ToArray();
        public void Dispose() => Kit.Dispose();
    }

    [Fact] // [AC-show-accessories-1] [AC-show-accessories-4]
    public void Worn_piece_is_edited_and_a_held_necklace_asks_for_one_in_place_reload()
    {
        using var s = new Scene();
        var o = s.Walk();
        Assert.Equal(1, Assert.Single(o.Changed).Value);
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, s.Kit.At());
        Assert.Equal(new ShowAccessoriesStage.ShownRow("Dress", "e0330 Body", true, true), Assert.Single(o.Shown));
        Assert.Empty(o.Left);
        Assert.Equal(["nek"], o.AwaitingLoad);
        Assert.Equal(Reveal.InPlace, o.Wants);
        Assert.False(o.Taken!(Blob()));
        Assert.False(o.Taken(null));
        Assert.True(o.Taken(Blob((Set, ShowAccessoriesKit.ShowsBoth))));
    }

    [Fact] // [AC-show-accessories-4]
    public void Auto_redraw_off_only_waits_for_the_next_load()
    {
        using var s = new Scene();
        var o = s.Walk(autoRedraw: false);
        Assert.NotEmpty(o.Changed);
        Assert.Equal((Reveal.None, "nek"), (o.Wants, Assert.Single(o.AwaitingLoad)));
        s.Served();
        Assert.Equal(["nek"], s.Walk(autoRedraw: false).AwaitingLoad);
        s.Loaded.Add("nek");                                  // the next load brought it
        Assert.Empty(s.Walk(autoRedraw: false).AwaitingLoad);
    }

    [Fact] // [EDGE-show-accessories-1]
    public void No_top_reads_nothing()
    {
        using var s = new Scene { NoTop = true };
        var o = s.Walk();
        Assert.Empty(o.Changed);
        Assert.Empty(o.Left);
        Assert.Equal((0, 0, 0), (s.BlobReads, s.Io.TableReads, s.Io.HolderReads));
        Assert.True(s.Undo().NothingRecorded);
    }

    [Fact] // [EDGE-show-accessories-2] [EDGE-show-accessories-38]
    public void Game_model_is_listed_only_when_it_hides()
    {
        // The model file decides: a mod that only retextures the game's top leaves it the game's.
        using var s = new Scene { Resolved = ShowAccessoriesKit.TopPath };
        var o = s.Walk();
        Assert.Empty(o.Changed);
        Assert.Equal(["game-item"], s.Reasons(o));
        Assert.Equal(["nek", "wrs"], o.Left.Select(l => l.Slot));
        s.Io.Game = Table(ShowAccessoriesKit.ShowsBoth);
        Assert.Empty(s.Walk().Left);
    }

    [Fact] // [EDGE-show-accessories-3]
    public void Own_output_preview_and_packs_are_never_written()
    {
        using var s = new Scene();
        var before = s.Kit.Text;
        s.Pack = true;
        Assert.Equal(["proteus-pack"], s.Reasons(s.Walk()));
        Assert.Equal(["proteus-pack"], s.Reasons(s.ShowNow()));
        s.Pack = false;
        s.Managed = s.Kit.Root;                               // Proteus's own output, a brush preview's folder in it included
        var preview = Path.Combine(s.Kit.Root, "livebrush", "top.mdl");
        Directory.CreateDirectory(Path.GetDirectoryName(preview)!);
        File.WriteAllText(preview, "");
        foreach (var file in new[] { s.Resolved!, preview })
        {
            s.Resolved = file;
            var o = s.ShowNow();
            Assert.Empty(o.Changed);
            Assert.Empty(o.Left);
        }
        Assert.Equal(before, s.Kit.Text);
        Assert.False(File.Exists(s.Kit.RecordFile));
    }

    [Fact] // [EDGE-show-accessories-5] [EDGE-show-accessories-6]
    public void Unreadable_metadata_or_table_writes_nothing()
    {
        using var s = new Scene();
        var before = s.Kit.Text;
        foreach (var blob in new[] { null, "", "not a blob", Convert.ToBase64String([9, 9, 9]) })
        {
            s.MetaBlob = blob;
            Assert.Equal(["meta-unreadable"], s.Reasons(s.Walk()));
        }
        s.MetaBlob = Blob();
        s.Io.Game = null;
        Assert.Equal(["game-table-unreadable"], s.Reasons(s.Walk()));
        Assert.Equal(before, s.Kit.Text);
        s.Io.Game = Table();
        Assert.NotEmpty(s.Walk().Changed);                    // tried again on the next walk
    }

    [Fact] // [EDGE-show-accessories-4]
    public void Old_format_mod_is_left()
    {
        using var s = new Scene("""{"FileVersion":3,"Name":"Old"}""");
        Assert.Equal(["legacy-mod"], s.Reasons(s.Walk()));
    }

    [Fact] // [EDGE-show-accessories-16]
    public void Switch_off_mid_run_stops_writes()
    {
        using var s = new Scene();
        var before = s.Kit.Text;
        Assert.Empty(s.Walk(mayWrite: () => false).Changed);
        int asked = 0;                                        // on when the walk began, off at the write
        var o = s.Walk(mayWrite: () => asked++ == 0);
        Assert.True(asked > 1);
        Assert.Empty(o.Changed);
        Assert.Equal(Reveal.None, o.Wants);
        Assert.Equal(before, s.Kit.Text);
        Assert.False(File.Exists(s.Kit.RecordFile));
    }

    [Fact] // [EDGE-show-accessories-20] [EDGE-show-accessories-42]
    public void Second_walk_writes_nothing()
    {
        using var s = new Scene();
        s.Walk();
        var (meta, record) = (s.Kit.Text, File.ReadAllText(s.Kit.RecordFile));
        foreach (var served in new[] { false, true })         // before Penumbra has read the edit, and after
        {
            if (served) s.Served();
            var o = s.Walk();
            Assert.Empty(o.Changed);
            Assert.Empty(o.Left);
            Assert.Equal(Reveal.None, o.Wants);               // so a reload can never repeat itself
            Assert.Null(o.Taken);
        }
        Assert.Equal((meta, record), (s.Kit.Text, File.ReadAllText(s.Kit.RecordFile)));
    }

    [Fact] // [EDGE-show-accessories-10] [EDGE-show-accessories-42]
    public void Another_mod_holding_the_same_value_is_named_once_penumbra_has_had_time()
    {
        // Another mod with more say also carries the game's entry over: after our edit Penumbra goes on serving that value.
        using var s = new Scene(ShowAccessoriesKit.Manifest(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla)));
        s.Served(ShowAccessoriesKit.Vanilla);
        Assert.NotEmpty(s.Walk().Changed);
        s.NowMs += WalkReveal.TakenTimeoutMs + 400;           // the walk after a wait that timed out
        var o = s.Walk();                                     // maybe only not read yet
        Assert.Empty(o.Left);
        Assert.Single(o.Shown);
        s.NowMs += ShowAccessoriesStage.SettledMs;
        o = s.Walk();
        Assert.Equal(["other-mod"], s.Reasons(o));
        Assert.Empty(o.Shown);
        Assert.Empty(o.AwaitingLoad);
        Assert.Empty(o.Changed);
        s.Served();                                           // ours decides again
        Assert.Empty(s.Walk().Left);
    }

    [Fact] // [EDGE-show-accessories-17]
    public void Gloves_or_hat_still_hiding_it_are_named_and_nothing_reloads()
    {
        using var s = new Scene { Gloves = HidingGloves, Hat = HidingHat };
        s.Io.Bracelets = true;
        var o = s.Walk();
        Assert.NotEmpty(o.Changed);
        Assert.Equal([("nek", "hat"), ("wrs", "gloves")], o.StillHidden);
        Assert.Equal(Reveal.None, o.Wants);
        Assert.Empty(o.AwaitingLoad);
    }

    [Fact] // [EDGE-show-accessories-18] [EDGE-show-accessories-25] [EDGE-show-accessories-26]
    public void Only_a_real_piece_reloads_and_an_unknown_one_waits()
    {
        using (var s = new Scene { Io = { Necklace = false, Bracelets = false } })
        {
            var o = s.Walk();
            Assert.NotEmpty(o.Changed);
            Assert.Equal((Reveal.None, 0), (o.Wants, o.AwaitingLoad.Count));
        }
        using (var s = new Scene { Io = { Necklace = null, Bracelets = false } })
        {
            var o = s.Walk();
            Assert.Equal((Reveal.None, "nek"), (o.Wants, Assert.Single(o.AwaitingLoad)));
        }
    }

    [Fact] // [AC-show-accessories-4] [AC-show-accessories-6]
    public void Show_now_redraws_for_an_earlier_edit_and_lifts_the_decline()
    {
        using var s = new Scene();
        s.Walk(autoRedraw: false);
        s.Served();
        Assert.Equal(Reveal.Redraw, s.ShowNow().Wants);       // written before, still not on the character
        s.Loaded.Add("nek");
        Assert.Equal(Reveal.None, s.ShowNow().Wants);

        s.Undo();
        s.MetaBlob = Blob();
        s.Loaded.Clear();
        Assert.Equal(["declined"], s.Reasons(s.Walk()));
        var o = s.ShowNow();
        Assert.NotEmpty(o.Changed);
        Assert.Equal(Reveal.Redraw, o.Wants);
    }

    [Fact] // [EDGE-show-accessories-14]
    public void Changed_since_is_left_until_asked()
    {
        using var s = new Scene();
        s.Walk();
        s.Kit.Edit(m => m["DefaultData"]!["Manipulations"]![0]!["Manipulation"]!["Entry"] = ShowAccessoriesKit.Vanilla);
        s.MetaBlob = Blob((Set, ShowAccessoriesKit.Vanilla));
        Assert.Equal(["changed-since"], s.Reasons(s.Walk()));
        Assert.NotEmpty(s.ShowNow().Changed);
    }

    [Fact] // [EDGE-show-accessories-13]
    public void Unreadable_record_is_left()
    {
        using var s = new Scene();
        Directory.CreateDirectory(Path.GetDirectoryName(s.Kit.RecordFile)!);
        File.WriteAllText(s.Kit.RecordFile, "{ not json");
        Assert.Equal(["record-unreadable"], s.Reasons(s.ShowNow()));
    }

    [Fact] // [AC-show-accessories-7]
    public void Undo_of_a_drawn_slot_asks_for_a_redraw_first()
    {
        using var s = new Scene();
        var before = s.Kit.Text;
        s.Walk();
        s.Served();
        s.Loaded.Add("wrs");                                  // Proteus's carrier, or a real piece
        var o = s.Undo();
        Assert.Equal((1, 0, 0), (o.Restored, o.Kept, o.Refused));
        Assert.True(o.HidesDrawn);
        Assert.Equal(Reveal.Redraw, o.Wants);
        Assert.False(o.Taken!(Blob((Set, ShowAccessoriesKit.ShowsBoth))));
        Assert.True(o.Taken(Blob()));                         // the override gone: the game's value again
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(before), System.Text.Json.Nodes.JsonNode.Parse(s.Kit.Text)));
    }

    [Fact] // [EDGE-show-accessories-39]
    public void Undo_of_an_undrawn_slot_never_redraws()
    {
        using var s = new Scene();
        s.Walk();
        s.Served();
        var o = s.Undo();
        Assert.NotEmpty(o.Changed);
        Assert.Equal((false, Reveal.None), (o.HidesDrawn, o.Wants));
    }

    [Fact] // [EDGE-show-accessories-23]
    public void Undo_with_nothing_recorded_reloads_nothing()
    {
        using var s = new Scene();
        var o = s.Undo();
        Assert.True(o.NothingRecorded);
        Assert.Empty(o.Changed);
        Assert.Equal(Reveal.None, o.Wants);
    }
}

/// <summary>The order in which a walk's changes reach the character (<see cref="WalkReveal"/>), on a fake clock.</summary>
public class ShowAccessoriesRevealTests
{
    internal sealed class Steps : WalkReveal.ISteps
    {
        internal readonly List<string> Did = [];
        internal int TakenAfterMs = int.MaxValue;
        internal bool InPlaceWorks = true;
        internal Action<Steps>? OnSleep;
        public bool Stopped { get; set; }
        public long NowMs { get; private set; }
        public void Sleep(int ms) { NowMs += ms; OnSleep?.Invoke(this); }
        public bool Reload(IReadOnlyList<VariantRepointPlan.RootReload> roots, string? redrawCause)
        {
            Did.Add("reload" + (redrawCause == null ? "" : "+redraw " + redrawCause));
            return true;
        }
        public string? MetaBlob() => NowMs >= TakenAfterMs ? "new" : "old";
        public bool ReloadInPlace() { Did.Add("in place"); return InPlaceWorks; }
        public void Redraw() => Did.Add("redraw");
    }

    private static readonly Func<string?, bool> Taken = b => b == "new";
    private static Dictionary<string, int> Root => new() { ["A"] = 1 };

    private static VariantRepointPlan.ReloadPlan Plan(Reveal wants, bool written = true, bool gearToo = false)
    {
        var show = new VariantRepointPlan.StageResult(VariantRepointPlan.ShowLabel, written ? Root : [], wants, YieldsToReconcile: true);
        return VariantRepointPlan.PlanReload(gearToo
            ? [VariantRepointPlan.GearResult(VariantRepointPlan.RunKind.Repoint, true, Root, []), show] : [show]);
    }

    [Fact] // [AC-show-accessories-4] [EDGE-show-accessories-40]
    public void Reload_then_entry_seen_then_reveal()
    {
        var s = new Steps { TakenAfterMs = 400 };
        Assert.Equal(new Brought(true, Reveal.InPlace, true), WalkReveal.BringOn(Plan(Reveal.InPlace), Taken, false, s));
        Assert.Equal(["reload", "in place"], s.Did);
        Assert.InRange(s.NowMs, 400, 600);

        s = new Steps();                                      // never taken: an automatic walk leaves it to the next load
        Assert.Equal(new Brought(true, Reveal.None, false), WalkReveal.BringOn(Plan(Reveal.InPlace), Taken, false, s));
        Assert.Equal(["reload"], s.Did);
        Assert.InRange(s.NowMs, 1500, 1700);

        s = new Steps();                                      // a button goes ahead
        Assert.Equal(new Brought(true, Reveal.Redraw, false), WalkReveal.BringOn(Plan(Reveal.Redraw), Taken, true, s));
        Assert.Equal(["reload", "redraw"], s.Did);

        s = new Steps();                                      // a button with nothing written waits for nothing
        Assert.Equal(new Brought(false, Reveal.Redraw, true), WalkReveal.BringOn(Plan(Reveal.Redraw, written: false), null, true, s));
        Assert.Equal(["redraw"], s.Did);
        Assert.Equal(0, s.NowMs);

        s = new Steps();                                      // nothing to reveal: reloaded, no wait
        Assert.Equal(new Brought(true, Reveal.None, true), WalkReveal.BringOn(Plan(Reveal.None), Taken, false, s));
        Assert.Equal(["reload"], s.Did);
        Assert.Equal(0, s.NowMs);
    }

    [Fact] // [EDGE-show-accessories-27]
    public void Refused_in_place_reload_waits_and_never_redraws()
    {
        var s = new Steps { TakenAfterMs = 0, InPlaceWorks = false };
        Assert.Equal(Reveal.None, WalkReveal.BringOn(Plan(Reveal.InPlace), Taken, false, s).Revealed);
        Assert.Equal(["reload", "in place"], s.Did);
    }

    [Fact] // [EDGE-show-accessories-24]
    public void Another_stages_redraw_keeps_its_hop_and_this_one_adds_nothing()
    {
        var s = new Steps();
        Assert.Equal(new Brought(true, Reveal.Redraw, true), WalkReveal.BringOn(Plan(Reveal.InPlace, gearToo: true), Taken, false, s));
        Assert.Equal(["reload+redraw gear variants"], s.Did);
        Assert.Equal(0, s.NowMs);
    }

    [Fact] // [EDGE-show-accessories-16]
    public void Unloading_while_waiting_reveals_nothing()
    {
        var s = new Steps { OnSleep = x => x.Stopped = true };
        Assert.Equal(Reveal.None, WalkReveal.BringOn(Plan(Reveal.Redraw), Taken, true, s).Revealed);
        Assert.Equal(["reload"], s.Did);
    }

    [Fact] // [AC-show-accessories-7] [EDGE-show-accessories-43]
    public void Rehost_waits_for_the_redraw_reports_timeout_and_stops_on_dispose()
    {
        var s = new Steps();
        bool moved = false;
        Assert.Equal("done", WalkReveal.Rehost(() => s.NowMs >= 300, () => { Assert.True(s.NowMs >= 300); return moved = true; }, s));
        Assert.True(moved);

        s = new Steps();                                      // the redraw never lands: tried anyway after 5 s
        Assert.Equal("timed-out", WalkReveal.Rehost(() => false, () => false, s));
        Assert.InRange(s.NowMs, 5000, 5100);

        s = new Steps { OnSleep = x => x.Stopped = true };
        Assert.Null(WalkReveal.Rehost(() => false, () => throw new InvalidOperationException("must not run"), s));
    }

    [Theory] // [AC-show-accessories-6] [AC-show-accessories-7] [EDGE-show-accessories-43]
    [InlineData("done")]
    [InlineData("timed-out")]
    public void Undo_result_outlives_the_walk_its_own_redraw_brings(string result)
    {
        var undo = new VariantRepointWatcher.ShowRunInfo("undo-worn", 1, Removed: 2, Kept: 1, Rehost: "running");
        var view = new VariantRepointWatcher.ShowView(LastRun: VariantRepointWatcher.ShowRunInfo.After(null, undo));
        // The undo's own reload and redraw bring an automatic walk, which finds the piece declined.
        view = view with { LastRun = VariantRepointWatcher.ShowRunInfo.After(view.LastRun, new("repoint")) };
        Assert.Same(undo, view.LastRun);
        view = view.Rehosted(undo, result);
        Assert.Equal(undo with { Rehost = result }, view.LastRun);

        // A run that wrote, or a button, is the new one; the earlier undo's overlay no longer speaks for it.
        var wrote = new VariantRepointWatcher.ShowRunInfo("repoint", 1, 1);
        Assert.Same(wrote, VariantRepointWatcher.ShowRunInfo.After(undo, wrote));
        var again = undo with { Removed = 3 };
        Assert.Same(again, VariantRepointWatcher.ShowRunInfo.After(undo, again));
        Assert.Same(again, new VariantRepointWatcher.ShowView(LastRun: again).Rehosted(undo, result).LastRun);
        var nothing = new VariantRepointWatcher.ShowRunInfo("show-worn-now");
        Assert.Same(nothing, VariantRepointWatcher.ShowRunInfo.After(undo, nothing));
        // "Changed nothing in the piece you are wearing" is not kept for the next piece.
        var walk = new VariantRepointWatcher.ShowRunInfo("repoint");
        Assert.Same(walk, VariantRepointWatcher.ShowRunInfo.After(new("undo-worn", NothingRecorded: true), walk));
    }

    [Fact] // [AC-show-accessories-5] [AC-show-accessories-8]
    public void With_the_switch_off_the_panel_does_not_go_on_about_an_earlier_piece()
    {
        var run = new VariantRepointWatcher.ShowRunInfo("show-worn-now", 1, 1);
        var view = new VariantRepointWatcher.ShowView(AwaitingLoad: ["nek"], Shown: [new("Dress", "e0330 Body", true, true)],
            Left: [new("Dress", "e0330 Body", "wrs", "other-mod")], StillHidden: [("wrs", "gloves")], LastRun: run).Outdated();
        Assert.Equal((0, 0, 0, 0), (view.AwaitingList.Count, view.ShownList.Count, view.LeftList.Count, view.StillHiddenList.Count));
        Assert.Same(run, view.LastRun);
        var watcher = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        Assert.Contains("if (!ShowOn) UpdateShow(v => v.Outdated());", Method(watcher, "private void OnEquip("));
        Assert.Contains("if (!ShowOn && change is (Glamourer.Api.Enums.StateChangeType.Design or", Method(watcher, "private void OnStateChangedAny("));
        Assert.Contains("if (!ShowOn) UpdateShow(v => v with { AwaitingLoad = null });", Method(watcher, "private void OnRedrawn("));
        Assert.Contains("AwaitingLoad: b.Redrew ? [] : o.AwaitingLoad", Method(watcher, "private void PublishShow("));
    }

    [Fact] // [EDGE-show-accessories-16]
    public void Every_hop_that_reaches_the_character_looks_again_for_an_unload()
    {
        var steps = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        steps = steps[steps.IndexOf("private sealed class RevealSteps(", StringComparison.Ordinal)..steps.IndexOf("private const int InPlaceEchoMs", StringComparison.Ordinal)];
        Assert.Equal(3, steps.Split("if (w.stopped) return false;").Length - 1);
        // Ours is the first redraw to land after this count, so it is taken with the redraw, not before the wait.
        int count = steps.IndexOf("RedrawsBefore = Interlocked.Read(ref w.redraws);", StringComparison.Ordinal);
        Assert.True(count > 0 && count < steps.IndexOf("w.compositor.RedrawForChangedModel(cause);", StringComparison.Ordinal));
        Assert.Equal(2, steps.Split("RedrawForChangedModel(").Length);
    }

    private static string Src(string rel) => File.ReadAllText(OldBiboSkinStageTests.SourcePath(rel)).Replace("\r\n", "\n");

    private static string Method(string src, string from)
    {
        int at = src.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at > 0, from);
        return src[at..src.IndexOf("\n    }\n", at, StringComparison.Ordinal)];
    }

    [Fact] // [AC-show-accessories-7] [EDGE-show-accessories-35] [EDGE-show-accessories-43]
    public void Undo_unloads_then_rehosts_then_redraws_only_if_withheld()
    {
        var rehost = Method(Src("Proteus/Services/CompositorService.Publish.cs"), "internal async Task<bool> RehostAfterAccessoriesHidden(");
        int composite = rehost.IndexOf("TriggerRecomposite(\"accessories hidden\", 0, skinFingerprintAuthoritative: true)", StringComparison.Ordinal);
        int redraw = rehost.IndexOf("if (!AutoRedrawOn) RedrawForChangedModel(\"show accessories\");", StringComparison.Ordinal);
        Assert.True(composite > 0 && redraw > composite);
        int failed = rehost.IndexOf("if (result is not { Success: true }) return false;", StringComparison.Ordinal);
        Assert.True(failed > composite && failed < redraw);   // a failed composite moved nothing, and redraws nothing
        // The first newer result counts, so a composite that superseded ours does too; unloading ends the wait.
        var wait = Method(Src("Proteus/Services/CompositorService.Trigger.cs"), "AwaitCompositeAsync(Action trigger");
        Assert.Contains("r.Epoch > startEpoch", wait);
        Assert.Contains("CreateLinkedTokenSource(stop)", wait);

        var watcher = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        // Only after the walk has let go of busy.
        var start = Method(watcher, "private bool Start(RunKind kind");
        Assert.True(start.IndexOf("after?.Invoke()", StringComparison.Ordinal) > start.IndexOf("Interlocked.Exchange(ref busy, 0)", StringComparison.Ordinal));
        Assert.Contains("undo && o.HidesDrawn && b.Redrew && compositor.SecondSkinActive ? \"running\" : \"none\"", watcher);
        Assert.Contains("stop.Cancel();", Method(watcher, "public void Dispose()"));
    }

    [Fact] // [EDGE-show-accessories-34]
    public void Automatic_edit_requests_no_recomposite()
    {
        var watcher = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        Assert.DoesNotContain("TriggerRecomposite", watcher);
        Assert.Contains("return kind == RunKind.ShowUndoWorn && undo is { Rehost: \"running\" }", watcher);   // the one rehost
        Assert.DoesNotContain("Recomposite", Src("Proteus/Services/ShowAccessories/ShowAccessoriesStage.cs"));
    }

    [Fact] // [EDGE-show-accessories-45]
    public void In_place_reload_uses_the_short_window_and_its_own_cause()
    {
        var watcher = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        Assert.Contains("ReloadGearInPlace(ShowLabel, InPlaceEchoMs)", watcher);
        Assert.Contains("InPlaceEchoMs = 250;", watcher);
        Assert.Contains("ReloadGearInPlace(\"live brush\", 1000)", Src("Proteus/Services/LiveBrushPreview.cs"));
        var reload = Method(Src("Proteus/Services/CompositorService.Publish.cs"), "public bool ReloadGearInPlace(");
        Assert.Contains("TickCount64 + echoMs", reload);
        Assert.Contains("Reloaded(cause)", reload);
    }

    [Fact] // [EDGE-show-accessories-20]
    public void Metadata_is_fetched_once_for_both_stages()
    {
        var watcher = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        Assert.Contains("var meta = new Lazy<string?>(() => OnFramework(penumbra.GetPlayerMetaManipulations, \"meta\"));", watcher);
        Assert.Contains("PenumbraMetaImc.Parse(meta.Value)", watcher);
        Assert.Contains("() => meta.Value)", watcher);
        // The only other read is the wait for Penumbra to serve the edit.
        Assert.Equal(3, watcher.Split("GetPlayerMetaManipulations").Length);
    }

    [Fact] // [EDGE-show-accessories-19]
    public void Walk_waits_for_other_writers()
    {
        // One walk for the three stages, so one gate: auto refit and the shader upgrade go first. A button waits only for
        // the walk itself, as its siblings' do; the manifest lock keeps its write apart from the others'.
        Assert.False(VariantRepointPlan.MayWalk(true, 0, false, false, false));
        Assert.False(VariantRepointPlan.MayWalk(false, 0, false, false, true));
        var watcher = Src("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs");
        Assert.Contains("if (!MayWalk(", Method(watcher, "private void OnFrameworkUpdate("));
        Assert.Contains("Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;", Method(watcher, "private bool Start(RunKind kind"));
    }
}
