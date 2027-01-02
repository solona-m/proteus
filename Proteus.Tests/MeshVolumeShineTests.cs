using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Services.MeshVolumeService;

namespace Proteus.Tests;

/// <summary>
/// The Shine slider's writes into a mod: always from the author's file, always undoable, and never over a file the author
/// updated since. Uncompressed masks, so the block codec is never asked.
/// </summary>
public sealed class MeshVolumeShineTests : IDisposable
{
    private const string Mask = "chara/human/c0201/obj/hair/h0001/texture/c0201h0001_hir_mask.tex";
    private const string Second = "option b/c0201h0001_hir_mask.tex";
    private const string Model = "chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl";

    private static readonly HairShineTexture.Codec NoBlocks = new((_, _, _, _) => null, (_, _, _) => []);

    private readonly string mod = Path.Combine(Path.GetTempPath(), "proteus-shine-" + Guid.NewGuid().ToString("N"));

    public MeshVolumeShineTests() => Directory.CreateDirectory(mod);

    public void Dispose()
    {
        try { Directory.Delete(mod, true); } catch (IOException) { }
    }

    /// <summary>The game closing at one moment: no handler of ours may tidy up after it.</summary>
    private sealed class GameClosed : Exception;

    private static byte[] Texture(byte green = 100, byte red = 140)
    {
        var tex = new byte[80 + 8 * 8 * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(tex, 0x00800000);
        BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(4), 0x1450);
        (tex[8], tex[10], tex[12], tex[14], tex[15], tex[28]) = (8, 8, 1, 1, 1, 80);
        for (int p = 80; p < tex.Length; p += 4) (tex[p], tex[p + 1], tex[p + 2], tex[p + 3]) = ((byte)p, green, red, 255);
        return tex;
    }

    private static byte[] Shiny(byte[] original, int percent) => HairShineTexture.Apply(original, percent, NoBlocks).Bytes!;

    private string At(string rel) => Path.Combine(mod, rel);
    private string BackupOf(string rel) => Path.Combine(mod, "Proteus", BackupSubdir, rel);
    private string AsideOf(string rel) => Path.Combine(mod, "Proteus", SupersededSubdir, rel);
    private string RecordPath => Path.Combine(mod, "Proteus", RecordFile);
    private byte[] Read(string rel) => File.ReadAllBytes(At(rel));

    private byte[] Put(string rel, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(rel))!);
        File.WriteAllBytes(At(rel), bytes);
        return bytes;
    }

    private ShineResult Set(int percent, string rel = Mask, Action<ShineStep, string>? at = null)
        => Assert.Single(SetShine(mod, [rel], percent, NoBlocks, at));

    private void StopAt(ShineStep step, int percent)
        => Assert.Throws<GameClosed>(() => SetShine(mod, [Mask], percent, NoBlocks, (s, _) => { if (s == step) throw new GameClosed(); }));

    private ShineState State(string rel = Mask) => JudgeShine(ReadRecord(mod), rel, At(rel), BackupOf(rel)).State;

    /// <summary>A model the brush changed, as its own save leaves it.</summary>
    private void Brushed()
    {
        Put(Model, [2, 2]);
        Directory.CreateDirectory(Path.GetDirectoryName(BackupOf(Model))!);
        File.WriteAllBytes(BackupOf(Model), [1, 1]);
        EditRecord(r => r["Files"]!.AsArray().Add(Model));
    }

    private void EditRecord(Action<JsonObject> edit)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
        var record = File.Exists(RecordPath) ? JsonNode.Parse(File.ReadAllText(RecordPath))!.AsObject() : new JsonObject { ["Files"] = new JsonArray() };
        edit(record);
        File.WriteAllText(RecordPath, record.ToJsonString());
    }

    /// <summary>Nothing of the slider's left anywhere in the mod.</summary>
    private void AssertClean(params string[] files)
        => Assert.Equal(files.Select(f => At(f)).Order(StringComparer.OrdinalIgnoreCase).Select(Path.GetFullPath),
                        Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories).Select(Path.GetFullPath).Order(StringComparer.OrdinalIgnoreCase));

    /// <summary>A hair port's own texture goes with the port; what Shine kept of it goes at the next undo, which would
    /// otherwise never finish.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Undo_drops_a_removed_ports_texture_and_finishes(bool withTheAuthorsMask)
    {
        const string ears = "Hair Ports/Option 1a2b3c/chara/human/c0801/obj/hair/h0001/texture/c0801h0001_ears0801.tex";
        var author = Put(Mask, Texture());
        Put(ears, Texture(green: 90));
        if (withTheAuthorsMask) Set(50);
        Set(50, ears);
        Directory.Delete(At("Hair Ports"), true);   // what Remove ports does to files nothing names any more

        var undone = Revert(mod);
        Assert.True(undone.Ok);
        Assert.Equal(withTheAuthorsMask ? 1 : 0, undone.FilesWritten);
        Assert.Equal(author, Read(Mask));
        AssertClean(Mask);
    }

    /// <summary>Only a port's texture may be given up: an author's file that is missing keeps its backup.</summary>
    [Fact]
    public void Undo_never_gives_up_the_backup_of_a_missing_author_texture()
    {
        Put(Mask, Texture());
        Set(50);
        Directory.Delete(At("chara"), true);

        Assert.False(Revert(mod).Ok);
        Assert.True(File.Exists(BackupOf(Mask)));
        Assert.Contains(Mask, ReadRecord(mod)!.Files);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-12")]
    public void Setting_twice_equals_setting_once_and_zero_restores_the_exact_file()
    {
        var author = Put(Mask, Texture());
        Assert.Equal(new ShineResult(Mask, true, ShineProblem.None), Set(80));
        Assert.True(Set(30).Wrote);
        Assert.Equal(Shiny(author, 30), Read(Mask));
        Assert.Equal(30, ShineOf(mod, Mask));
        Assert.Null(ReadRecord(mod)!.ShineOf(Mask)!.Previous);
        Assert.Equal(author, File.ReadAllBytes(BackupOf(Mask)));

        Assert.True(Set(0).Wrote);
        Assert.Equal(author, Read(Mask));
        Assert.Equal(0, ShineOf(mod, Mask));
        AssertClean(Mask);

        Assert.Equal(new ShineResult(Mask, false, ShineProblem.None), Set(0));   // nothing to put back
        AssertClean(Mask);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-15")]
    public void Undo_saved_changes_restores_model_and_mask_and_zero_restores_only_the_mask()
    {
        var author = Put(Mask, Texture());
        Brushed();
        Set(60);
        Set(0);
        Assert.Equal(author, Read(Mask));
        Assert.Equal([2, 2], Read(Model));
        Assert.Equal([Model], ReadRecord(mod)!.Files);
        Assert.Equal([1, 1], File.ReadAllBytes(BackupOf(Model)));

        Set(60);
        var undone = Revert(mod);
        Assert.Equal((true, 2, 0, 0), (undone.Ok, undone.FilesWritten, undone.TexturesKept, undone.TexturesStuck));
        Assert.Equal(author, Read(Mask));
        Assert.Equal([1, 1], Read(Model));
        AssertClean(Mask, Model);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-34")]
    public void Each_options_mask_uses_its_own_original()
    {
        byte[] a = Put(Mask, Texture(green: 100)), b = Put(Second, Texture(green: 200));
        Assert.All(SetShine(mod, [Mask, Second.Replace('/', '\\'), Second], 70, NoBlocks), r => Assert.True(r.Wrote));
        Assert.Equal(Shiny(a, 70), Read(Mask));
        Assert.Equal(Shiny(b, 70), Read(Second));
        SetShine(mod, [Mask, Second], 0, NoBlocks);
        Assert.Equal(a, Read(Mask));
        Assert.Equal(b, Read(Second));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-41")]
    public void A_changed_file_becomes_the_original_and_is_never_overwritten_by_undo()
    {
        var old = Put(Mask, Texture());
        Set(60);
        var update = Put(Mask, Texture(green: 180));
        Assert.Equal(ShineState.Changed, State());
        Assert.Equal(0, ShineOf(mod, Mask));

        Set(40);
        Assert.Equal(Shiny(update, 40), Read(Mask));
        Assert.Equal(update, File.ReadAllBytes(BackupOf(Mask)));
        Assert.Equal(old, File.ReadAllBytes(AsideOf(Mask)));
        Assert.True(Revert(mod).Ok);
        Assert.Equal(update, Read(Mask));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-42")]
    public void Missing_backup_of_our_own_output_or_unreadable_record_changes_nothing()
    {
        var author = Put(Mask, Texture());
        Set(60);
        File.Delete(BackupOf(Mask));
        var (shiny, record) = (Read(Mask), File.ReadAllText(RecordPath));
        foreach (int percent in new[] { 0, 30 })
        {
            Assert.Equal(new ShineResult(Mask, false, ShineProblem.BackupMissing), Set(percent));
            Assert.Equal(shiny, Read(Mask));
            Assert.Equal(record, File.ReadAllText(RecordPath));
        }
        Assert.False(Revert(mod).Ok);
        Assert.Equal(shiny, Read(Mask));

        Put(Mask, author);
        File.WriteAllText(RecordPath, "{ not json");
        Assert.Equal(new ShineResult(Mask, false, ShineProblem.RecordUnreadable), Set(30));
        Assert.Equal(author, Read(Mask));
        Assert.Equal("{ not json", File.ReadAllText(RecordPath));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-43")]
    [InlineData(ShineStep.Prepared)]
    [InlineData(ShineStep.Recorded)]
    [InlineData(ShineStep.Moved)]
    public void A_stop_on_the_first_set_or_a_failed_write_can_be_undone(object at)
    {
        var author = Put(Mask, Texture());
        StopAt((ShineStep)at, 60);
        bool moved = (ShineStep)at == ShineStep.Moved;
        Assert.Equal(moved ? ShineState.Ours : ShineState.Original, State());
        Assert.Equal(moved ? 60 : 0, ShineOf(mod, Mask));
        Set(0);
        Assert.Equal(author, Read(Mask));
        AssertClean(Mask);

        // A program holding the texture: nothing changes, and no trace of the attempt stays.
        using (new FileStream(At(Mask), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(new ShineResult(Mask, false, ShineProblem.NotWritten), Set(60));
        Assert.Equal(author, Read(Mask));
        AssertClean(Mask);

        // The same on a second set keeps the first one's value.
        Set(30);
        using (new FileStream(At(Mask), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(ShineProblem.NotWritten, Set(60).Problem);
        Assert.Equal(30, ShineOf(mod, Mask));
        Assert.Null(ReadRecord(mod)!.ShineOf(Mask)!.Previous);
        Assert.True(Revert(mod).Ok);
        Assert.Equal(author, Read(Mask));
        AssertClean(Mask);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-45")]
    public void A_file_changed_during_the_encode_is_not_written()
    {
        Put(Mask, Texture());
        var update = Texture(green: 180);
        var result = Set(60, at: (step, _) =>
        {
            if (step != ShineStep.Prepared) return;
            File.WriteAllBytes(At(Mask), update);
            File.SetLastWriteTimeUtc(At(Mask), DateTime.UtcNow.AddSeconds(3));   // the same length, so only the time tells
        });
        Assert.Equal(new ShineResult(Mask, false, ShineProblem.ChangedMeanwhile), result);
        Assert.Equal(update, Read(Mask));
        AssertClean(Mask);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-47")]
    public void Hostile_record_entries_are_dropped_or_clamped()
    {
        Put(Mask, Texture());
        Put(Second, Texture());
        EditRecord(r =>
        {
            foreach (var f in new[] { Mask, Model, "../outside.tex" }) r["Files"]!.AsArray().Add(f);
            JsonObject Entry(int percent, string? hash) => new() { ["Percent"] = percent, ["Hash"] = hash };
            var mine = Entry(900, "AB");
            mine["Previous"] = Entry(-5, "CD");
            r["Shine"] = new JsonObject
            {
                [Mask.Replace('/', '\\')] = mine, [Model] = Entry(5, "AB"), ["../outside.tex"] = Entry(5, "AB"),
                [Second] = Entry(5, "AB"), ["c:/x.tex"] = Entry(5, "AB"), ["nothing.tex"] = null,
            };
        });
        var record = ReadRecord(mod)!;
        Assert.Equal([Mask], record.Shine!.Keys);
        Assert.Equal(new ShineEntry(100, "AB", new ShineEntry(0, "CD")), record.ShineOf(Mask));
        Assert.Equal(ShineProblem.Missing, Set(50, "../outside.tex").Problem);

        EditRecord(r => r["Shine"]![Mask.Replace('/', '\\')]!["Hash"] = null);
        Assert.Null(ReadRecord(mod)!.Shine);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-49")]
    public void A_stroke_saved_between_preparing_and_writing_keeps_its_entry()
    {
        var author = Put(Mask, Texture());
        Assert.True(Set(60, at: (step, _) => { if (step == ShineStep.Prepared) Brushed(); }).Wrote);
        Assert.Equal([Model, Mask], ReadRecord(mod)!.Files);

        // An entry changed for this very mask stops it instead.
        var shiny = Read(Mask);
        var result = Set(20, at: (step, _) => { if (step == ShineStep.Prepared) EditRecord(r => r["Shine"]![Mask]!["Percent"] = 7); });
        Assert.Equal(ShineProblem.ChangedMeanwhile, result.Problem);
        Assert.Equal(shiny, Read(Mask));
        Revert(mod);
        Assert.Equal(author, Read(Mask));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-53")]
    [InlineData(ShineStep.Recorded, 30)]
    [InlineData(ShineStep.Moved, 60)]
    public void A_stop_on_the_second_set_is_still_ours(object at, int holds)
    {
        var author = Put(Mask, Texture());
        Set(30);
        StopAt((ShineStep)at, 60);
        Assert.Equal((ShineState.Ours, holds), (State(), ShineOf(mod, Mask)));
        Assert.True(Revert(mod).Ok);
        Assert.Equal(author, Read(Mask));
        AssertClean(Mask);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-53")]
    public void Two_stops_in_a_row_are_still_ours()
    {
        var author = Put(Mask, Texture());
        Set(30);
        StopAt(ShineStep.Recorded, 60);
        StopAt(ShineStep.Recorded, 80);
        Assert.Equal((ShineState.Ours, 30), (State(), ShineOf(mod, Mask)));
        Assert.True(Revert(mod).Ok);
        Assert.Equal(author, Read(Mask));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-55")]
    public void Undo_handles_only_a_changed_mask()
    {
        var old = Put(Mask, Texture());
        Set(60);
        var update = Put(Mask, Texture(green: 180));
        var undone = Revert(mod);
        Assert.Equal((true, 0, 1, 0), (undone.Ok, undone.FilesWritten, undone.TexturesKept, undone.TexturesStuck));
        Assert.Equal(update, Read(Mask));
        Assert.Equal(old, File.ReadAllBytes(AsideOf(Mask)));
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-55")]
    public void Undo_keeps_a_changed_mask_and_restores_the_model_beside_it()
    {
        Put(Mask, Texture());
        Set(60);
        Brushed();
        var update = Put(Mask, Texture(green: 180));
        var undone = Revert(mod);
        Assert.Equal((true, 1, 1), (undone.Ok, undone.FilesWritten, undone.TexturesKept));
        Assert.Equal(update, Read(Mask));
        Assert.Equal([1, 1], Read(Model));
        Assert.False(File.Exists(RecordPath));
        Assert.False(Directory.Exists(Path.Combine(mod, "Proteus", BackupSubdir)));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-56")]
    public void Zero_on_a_changed_file_leaves_it_and_sets_the_backup_aside()
    {
        var old = Put(Mask, Texture());
        Set(60);
        var update = Put(Mask, Texture(green: 180));
        Assert.Equal(new ShineResult(Mask, false, ShineProblem.None), Set(0));
        Assert.Equal(update, Read(Mask));
        Assert.Equal(old, File.ReadAllBytes(AsideOf(Mask)));
        AssertClean(Mask, Path.GetRelativePath(mod, AsideOf(Mask)));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-57")]
    [InlineData("set")]
    [InlineData("stopped set")]
    [InlineData("zero")]
    [InlineData("undo")]
    public void A_dropped_shine_field_is_unknown(string then)
    {
        var author = Put(Mask, Texture());
        Set(60);
        EditRecord(r => r.Remove("Shine"));
        Assert.Equal((ShineState.Unknown, (int?)null), (State(), ShineOf(mod, Mask)));
        if (then == "set") { Set(30); Assert.Equal(Shiny(author, 30), Read(Mask)); return; }
        if (then == "stopped set") { StopAt(ShineStep.Recorded, 30); Assert.Equal(ShineState.Unknown, State()); }
        if (then == "undo") Assert.True(Revert(mod).Ok);
        else Set(0);
        Assert.Equal(author, Read(Mask));
        AssertClean(Mask);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-59")]
    public void A_backup_that_cannot_be_set_aside_stays_recorded()
    {
        var old = Put(Mask, Texture());
        Set(60);
        var update = Put(Mask, Texture(green: 180));
        var record = File.ReadAllText(RecordPath);
        using (new FileStream(BackupOf(Mask), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(ShineProblem.BackupStuck, Set(30).Problem);
            Assert.Equal(ShineProblem.BackupStuck, Set(0).Problem);
            var undone = Revert(mod);
            Assert.Equal((false, 1), (undone.Ok, undone.TexturesStuck));
        }
        Assert.Equal(update, Read(Mask));
        Assert.Equal(old, File.ReadAllBytes(BackupOf(Mask)));
        Assert.Equal(record, File.ReadAllText(RecordPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-63")]
    public void An_orphan_backup_is_never_taken_for_the_original()
    {
        var now = Put(Mask, Texture());
        var stray = Texture(green: 10);
        Directory.CreateDirectory(Path.GetDirectoryName(BackupOf(Mask))!);
        File.WriteAllBytes(BackupOf(Mask), stray);
        Assert.Equal(ShineState.Changed, State());
        Set(60);
        Assert.Equal(Shiny(now, 60), Read(Mask));
        Assert.Equal(stray, File.ReadAllBytes(AsideOf(Mask)));
        Set(0);
        Assert.Equal(now, Read(Mask));

        Directory.CreateDirectory(Path.GetDirectoryName(BackupOf(Mask))!);
        File.WriteAllBytes(BackupOf(Mask), now);
        Assert.Equal(ShineState.Original, State());
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-64")]
    [InlineData("set")]
    [InlineData("zero")]
    [InlineData("undo")]
    public void A_stop_between_the_two_backups_does_not_get_stuck(string then)
    {
        Put(Mask, Texture());
        Set(60);
        var update = Put(Mask, Texture(green: 180));
        StopAt(ShineStep.BackupSetAside, 30);
        Assert.False(File.Exists(BackupOf(Mask)));
        if (then == "set") { Assert.True(Set(30).Wrote); Assert.Equal(Shiny(update, 30), Read(Mask)); Set(0); }
        else if (then == "zero") Assert.Equal(ShineProblem.None, Set(0).Problem);
        else Assert.True(Revert(mod).Ok);
        Assert.Equal(update, Read(Mask));
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-65")]
    public void A_second_set_aside_backup_keeps_the_first()
    {
        var first = Put(Mask, Texture(green: 100));
        Set(60);
        var second = Put(Mask, Texture(green: 150));
        Set(60);
        Put(Mask, Texture(green: 200));
        Set(0);
        var kept = Directory.GetFiles(Path.GetDirectoryName(AsideOf(Mask))!).Select(File.ReadAllBytes).ToList();
        Assert.Equal(2, kept.Count);
        Assert.Contains(kept, k => k.SequenceEqual(first));
        Assert.Contains(kept, k => k.SequenceEqual(second));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-67")]
    [InlineData(false)]
    [InlineData(true)]
    public void Own_leftover_temporary_files_are_cleared_and_no_others(bool undo)
    {
        Put(Mask, Texture());
        Set(30);
        string hex = new('a', 32);
        string mine = At(Mask) + $".{hex}.tmp";
        string[] others = [At(Mask) + ".tmp", At(Mask) + ".notes.tmp", Path.Combine(Path.GetDirectoryName(At(Mask))!, $"other.tex.{hex}.tmp")];
        foreach (var f in others.Append(mine)) File.WriteAllText(f, "x");
        if (undo) Revert(mod);
        else Set(60);
        Assert.False(File.Exists(mine));
        Assert.All(others, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-43")]
    public void An_encoder_that_throws_fails_its_own_texture_and_no_other()
    {
        var author = Put(Mask, Texture());
        var packed = Texture();
        BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), 0x6432);   // BC7, so the codec is asked
        Put(Second, packed);
        var broken = new HairShineTexture.Codec((_, _, w, h) => new byte[w * h * 4], (_, _, _) => throw new InvalidOperationException("no encoder"));

        var results = SetShine(mod, [Second, Mask], 50, broken);
        Assert.Equal([new ShineResult(Second, false, ShineProblem.NotWritten), new ShineResult(Mask, true, ShineProblem.None)], results);
        Assert.Equal(packed, Read(Second));
        Assert.Equal(Shiny(author, 50), Read(Mask));
        Assert.Equal([Mask], ReadRecord(mod)!.Files);
        Assert.False(File.Exists(BackupOf(Second)));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-38")]
    public void A_texture_that_cannot_take_shine_is_left_alone()
    {
        var odd = Texture();
        BinaryPrimitives.WriteUInt32LittleEndian(odd.AsSpan(4), 0x6230);
        Put(Mask, odd);
        Assert.Equal(ShineProblem.Unsupported, Set(50).Problem);
        Put(Second, [1, 2, 3]);
        Assert.Equal(ShineProblem.Unreadable, Set(50, Second).Problem);
        Assert.Equal(ShineProblem.Missing, Set(50, "gone.tex").Problem);
        Assert.Equal(odd, Read(Mask));
        AssertClean(Mask, Second);
    }
}
