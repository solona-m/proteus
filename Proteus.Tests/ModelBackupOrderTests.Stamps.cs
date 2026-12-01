using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #146: undo order follows each feature's LAST edit (its edit stamp), not only its first backup. Times are set
/// explicitly: the model file's time is what a write leaves, and a backup's time is the file's time when copied.
/// </summary>
public partial class ModelBackupOrderTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, 123, DateTimeKind.Utc);
    private const string Toggles = MeshToggleService.BackupSubdir, Brush = MeshVolumeService.BackupSubdir;

    private string ModelPath => Path.Combine(root, Rel.Replace('/', Path.DirectorySeparatorChar));
    private string StampFile(string subdir) => Path.Combine(root, SidecarDiscoveryService.SidecarSubdir,
        ModelBackupOrder.EditTimesSubdir, subdir, Rel.Replace('/', Path.DirectorySeparatorChar) + ".edit");
    private string BackupFile(string subdir) => Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, subdir,
        Rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A feature writes the model at <paramref name="at"/> (bytes <paramref name="b"/>) and stamps it.</summary>
    private void Write(string subdir, DateTime at, byte b)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        File.WriteAllBytes(ModelPath, [b, b, b]);
        File.SetLastWriteTimeUtc(ModelPath, at);
        ModelBackupOrder.NoteChanged(root, subdir, Rel);
    }

    private void Records(params string[] subdirs)
    {
        var dir = Path.Combine(root, SidecarDiscoveryService.SidecarSubdir);
        Directory.CreateDirectory(dir);
        foreach (var s in subdirs)
        {
            if (s == Toggles)
                File.WriteAllText(Path.Combine(dir, MeshToggleService.RecordFile),
                    "{\"Items\":[{\"GroupName\":\"Proteus Switches\",\"SetId\":1,\"Slot\":\"dwn\",\"Files\":[\"" + Rel
                  + "\"],\"Toggles\":{\"Bow\":\"a\"}}]}");
            if (s == Brush)
                File.WriteAllText(Path.Combine(dir, MeshVolumeService.RecordFile), "{\"Files\":[\"" + Rel + "\"]}");
        }
    }

    /// <summary>The issue's repro: brush (T0 → T1), switches (T1 → T2), brush again (T3).</summary>
    private void BrushSwitchBrush()
    {
        Backup(Brush, T0); Write(Brush, T0.AddSeconds(10), 1);
        Backup(Toggles, T0.AddSeconds(10)); Write(Toggles, T0.AddSeconds(20), 2);
        Write(Brush, T0.AddSeconds(30), 3);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-1")]
    [Trait("Plan", "EDGE-146-backup-order-14")]
    public void Undo_after_brush_switch_brush_is_refused_and_keeps_the_later_brush()
    {
        BrushSwitchBrush();
        Records(Toggles, Brush);
        var before = File.ReadAllBytes(ModelPath);
        var backup = File.ReadAllBytes(BackupFile(Toggles));

        var result = MeshToggleService.Revert(root);

        Assert.False(result.Ok);
        Assert.Equal(before, File.ReadAllBytes(ModelPath));
        Assert.Equal(backup, File.ReadAllBytes(BackupFile(Toggles)));
        Assert.True(File.Exists(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, MeshToggleService.RecordFile)));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    [Trait("Plan", "EDGE-146-backup-order-13")]
    public void In_turns_refuses_both_undos_and_writes_nothing()
    {
        BrushSwitchBrush();
        Records(Toggles, Brush);
        var snapshot = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                                .ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f)));

        var toggles = MeshToggleService.Revert(root);
        var brush = MeshVolumeService.Revert(root);

        var expectToggles = ModelBackupOrder.InTurnsMessage(new ModelBackupOrder.Later("the brush", true, Rel, $"Proteus/{Brush}/{Rel}"));
        var expectBrush = ModelBackupOrder.InTurnsMessage(new ModelBackupOrder.Later("part switches", true, Rel, $"Proteus/{Brush}/{Rel}"));
        Assert.False(toggles.Ok);
        Assert.Equal(expectToggles, toggles.Message);
        Assert.False(brush.Ok);
        Assert.Equal(expectBrush, brush.Message);
        Assert.Contains(Rel, toggles.Message);
        Assert.Contains($"Proteus/{Brush}/{Rel}", toggles.Message);
        Assert.DoesNotContain("copy it back", toggles.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(char.IsUpper(toggles.Message[0]));   // "The brush and …", never "the brush and …"
        Assert.True(char.IsUpper(brush.Message[0]));
        Assert.Equal(snapshot, Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                                        .ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f))));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    public void Interleave_is_in_turns_both_ways_and_names_the_older_backup()
    {
        BrushSwitchBrush();
        var t = ModelBackupOrder.LaterEdit(root, Toggles, Rel)!.Value;
        var b = ModelBackupOrder.LaterEdit(root, Brush, Rel)!.Value;
        Assert.True(t.InTurns);
        Assert.True(b.InTurns);
        Assert.Equal("the brush", t.Name);
        Assert.Equal("part switches", b.Name);
        Assert.Equal($"Proteus/{Brush}/{Rel}", t.OriginalAt);
        Assert.Equal($"Proteus/{Brush}/{Rel}", b.OriginalAt);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-3")]
    public void Brush_undo_is_refused_after_switch_brush_switch()
    {
        Backup(Toggles, T0); Write(Toggles, T0.AddSeconds(10), 1);
        Backup(Brush, T0.AddSeconds(10)); Write(Brush, T0.AddSeconds(20), 2);
        Write(Toggles, T0.AddSeconds(30), 3);
        Records(Toggles, Brush);

        var result = MeshVolumeService.Revert(root);

        Assert.False(result.Ok);
        Assert.Equal([3, 3, 3], File.ReadAllBytes(ModelPath));
        Assert.True(ModelBackupOrder.LaterEdit(root, Brush, Rel)!.Value.InTurns);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-5")]
    [Trait("Plan", "EDGE-146-backup-order-1")]
    public void Switches_then_brush_keeps_todays_refusal_text()
    {
        Backup(Toggles, T0); Write(Toggles, T0.AddSeconds(10), 1);
        Backup(Brush, T0.AddSeconds(10)); Write(Brush, T0.AddSeconds(20), 2);
        Records(Toggles);

        var result = MeshToggleService.Revert(root);

        Assert.False(result.Ok);
        Assert.Equal(ModelBackupOrder.BlockedMessage("the brush"), result.Message);
        Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));   // the stamp equals the brush backup: a tie
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-5")]
    [Trait("Plan", "AC-146-backup-order-6")]
    public void Brush_twice_then_switches_undo_is_allowed()
    {
        Backup(Brush, T0); Write(Brush, T0.AddSeconds(10), 1); Write(Brush, T0.AddSeconds(20), 2);
        Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));   // own saves never block own undo
        Backup(Toggles, T0.AddSeconds(20)); Write(Toggles, T0.AddSeconds(30), 3);

        Assert.Null(ModelBackupOrder.LaterEdit(root, Toggles, Rel));
        var brush = ModelBackupOrder.LaterEdit(root, Brush, Rel)!.Value;
        Assert.Equal("part switches", brush.Name);
        Assert.False(brush.InTurns);
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-1")]
    public void Stamp_equal_to_the_next_backup_does_not_block()
    {
        Backup(Toggles, T0); Write(Toggles, T0.AddSeconds(10), 1);
        Backup(Brush, T0.AddSeconds(10));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-6")]
    [Trait("Plan", "EDGE-146-backup-order-16")]
    public void NoteEdit_with_equal_bytes_writes_nothing()
    {
        Backup(Brush, T0);
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        File.WriteAllBytes(ModelPath, [1, 2, 3]);
        ModelBackupOrder.NoteEdit(root, Brush, Rel, [1, 2, 3], [1, 2, 3]);
        Assert.False(File.Exists(StampFile(Brush)));
        ModelBackupOrder.NoteEdit(root, Brush, Rel, [1, 2, 3], [1, 2, 4]);
        Assert.True(File.Exists(StampFile(Brush)));
    }

    [Theory]
    [Trait("Plan", "AC-146-backup-order-7")]
    [Trait("Plan", "EDGE-146-backup-order-2")]
    [InlineData(0L)]
    [InlineData(OneSecondTicks)]
    [InlineData(TwoSecondTicks)]
    public void Without_stamps_every_pair_matches_the_first_backup_rule(long offset)
    {
        var subdirs = ModelBackupOrder.FeatureSubdirs().Where(s => s != Proteus.Services.Matcap.MatcapWriter.BackupSubdir).ToList();
        var basis = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(offset);
        foreach (var a in subdirs)
        foreach (var b in subdirs)
        {
            if (a == b) continue;
            try { Directory.Delete(root, true); } catch { }
            Backup(a, basis);
            Backup(b, basis.AddSeconds(5));
            Assert.NotNull(ModelBackupOrder.LaterEdit(root, a, Rel));
            Assert.False(ModelBackupOrder.LaterEdit(root, a, Rel)!.Value.InTurns);
            Assert.Null(ModelBackupOrder.LaterEdit(root, b, Rel));
        }
    }

    private const long OneSecondTicks = 10_000_000, TwoSecondTicks = 20_000_000;

    [Fact]
    [Trait("Plan", "AC-146-backup-order-8")]
    [Trait("Plan", "EDGE-146-backup-order-20")]
    public void No_stamp_is_named_like_a_game_file()
    {
        BrushSwitchBrush();
        var stamps = Directory.GetFiles(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, ModelBackupOrder.EditTimesSubdir),
                                        "*", SearchOption.AllDirectories);
        Assert.Equal(2, stamps.Length);
        string[] game = [".mdl", ".mtrl", ".tex", ".atex", ".sklb", ".skp", ".pbd", ".phyb", ".eid", ".imc", ".avfx", ".pap", ".tmb", ".shpk", ".scd"];
        Assert.All(stamps, s =>
        {
            Assert.EndsWith(".edit", s);
            Assert.DoesNotContain(game, g => s.EndsWith(g, StringComparison.OrdinalIgnoreCase));
            Assert.True(new FileInfo(s).Length > 0);
        });
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-9")]
    [Trait("Plan", "EDGE-146-backup-order-17")]
    public void Reinstalled_mod_ignores_stamps_and_never_deadlocks()
    {
        BrushSwitchBrush();
        // Penumbra's installer: every file's time is its extraction time, in breadth-first order (alphabetical
        // folders), the deeper stamps after the backups.
        var t = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(BackupFile(Brush), t.AddSeconds(1));      // meshvolume-backup
        File.SetLastWriteTimeUtc(BackupFile(Toggles), t.AddSeconds(2));    // parts-backup
        File.SetLastWriteTimeUtc(StampFile(Brush), t.AddSeconds(3));
        File.SetLastWriteTimeUtc(StampFile(Toggles), t.AddSeconds(4));

        var toggles = ModelBackupOrder.LaterEdit(root, Toggles, Rel);
        var brush = ModelBackupOrder.LaterEdit(root, Brush, Rel);
        Assert.Null(toggles);                                   // the first-backup rule on the new times
        Assert.NotNull(brush);
        Assert.False(brush!.Value.InTurns);
    }

    private static DateTime FloorTo(DateTime t, long ticks) => new(t.Ticks - t.Ticks % ticks, DateTimeKind.Utc);

    [Fact]
    [Trait("Plan", "AC-146-backup-order-10")]
    [Trait("Plan", "EDGE-146-backup-order-18")]
    public void Two_second_archive_keeps_ties_and_interleaves()
    {
        // Interleaved at least 2 s apart: still in turns after every backup is floored to 2 s.
        BrushSwitchBrush();
        File.SetLastWriteTimeUtc(BackupFile(Brush), FloorTo(T0, TwoSecondTicks));
        File.SetLastWriteTimeUtc(BackupFile(Toggles), FloorTo(T0.AddSeconds(10), TwoSecondTicks));
        Assert.True(ModelBackupOrder.LaterEdit(root, Toggles, Rel)!.Value.InTurns);

        // The AC-5 tie survives.
        try { Directory.Delete(root, true); } catch { }
        Backup(Toggles, T0); Write(Toggles, T0.AddSeconds(10), 1);
        Backup(Brush, T0.AddSeconds(10));
        File.SetLastWriteTimeUtc(BackupFile(Toggles), FloorTo(T0, TwoSecondTicks));
        File.SetLastWriteTimeUtc(BackupFile(Brush), FloorTo(T0.AddSeconds(10), TwoSecondTicks));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));

        // Inside one 2-second window: missed (under-report only).
        try { Directory.Delete(root, true); } catch { }
        var w = new DateTime(2026, 1, 1, 0, 0, 10, DateTimeKind.Utc);
        Backup(Brush, w); Write(Brush, w.AddMilliseconds(100), 1);
        Backup(Toggles, w.AddMilliseconds(100)); Write(Toggles, w.AddMilliseconds(200), 2);
        Write(Brush, w.AddMilliseconds(300), 3);
        File.SetLastWriteTimeUtc(BackupFile(Toggles), FloorTo(w.AddMilliseconds(100), TwoSecondTicks));
        Assert.False(ModelBackupOrder.LaterEdit(root, Toggles, Rel)?.InTurns ?? false);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-10")]
    [Trait("Plan", "EDGE-146-backup-order-24")]
    public void One_second_archive_never_refuses_beyond_todays_rule()
    {
        // Odd second: the brush stamp no longer validates, so the first-backup rule decides (brush older → no block).
        var odd = new DateTime(2026, 1, 1, 0, 0, 11, 400, DateTimeKind.Utc);
        Backup(Brush, odd); Write(Brush, odd.AddSeconds(4), 1);
        Backup(Toggles, odd.AddSeconds(4)); Write(Toggles, odd.AddSeconds(8), 2);
        Write(Brush, odd.AddSeconds(12), 3);
        File.SetLastWriteTimeUtc(BackupFile(Brush), FloorTo(odd, OneSecondTicks));
        File.SetLastWriteTimeUtc(BackupFile(Toggles), FloorTo(odd.AddSeconds(4), OneSecondTicks));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Toggles, Rel));

        // The tie holds on whole seconds too.
        try { Directory.Delete(root, true); } catch { }
        Backup(Toggles, odd); Write(Toggles, odd.AddSeconds(4), 1);
        Backup(Brush, odd.AddSeconds(4));
        File.SetLastWriteTimeUtc(BackupFile(Toggles), FloorTo(odd, OneSecondTicks));
        File.SetLastWriteTimeUtc(BackupFile(Brush), FloorTo(odd.AddSeconds(4), OneSecondTicks));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-3")]
    public void A_stamp_for_another_backup_lifetime_is_ignored()
    {
        BrushSwitchBrush();
        File.SetLastWriteTimeUtc(BackupFile(Brush), T0.AddMilliseconds(-5));   // a new lifetime of the brush backup
        Assert.Null(ModelBackupOrder.LaterEdit(root, Toggles, Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-4")]
    public void A_stamp_without_a_backup_blocks_nothing()
    {
        BrushSwitchBrush();
        File.Delete(BackupFile(Brush));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Toggles, Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-5")]
    public void Failed_stamp_rewrite_keeps_the_old_stamp()
    {
        Backup(Toggles, T0); Write(Toggles, T0.AddSeconds(10), 1);
        var old = File.ReadAllText(StampFile(Toggles));
        File.SetAttributes(StampFile(Toggles), FileAttributes.ReadOnly);
        try
        {
            Write(Toggles, T0.AddSeconds(20), 2);   // the rewrite fails; nothing throws
            Assert.Equal(old, File.ReadAllText(StampFile(Toggles)));
            Backup(Brush, T0.AddSeconds(20));
            Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));   // an old stamp only under-reports
        }
        finally { File.SetAttributes(StampFile(Toggles), FileAttributes.Normal); }
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-5")]
    public void A_directory_at_the_stamp_path_never_throws()
    {
        Backup(Toggles, T0);
        Directory.CreateDirectory(StampFile(Toggles));
        Write(Toggles, T0.AddSeconds(10), 1);
        Assert.True(Directory.Exists(StampFile(Toggles)));
        Backup(Brush, T0.AddSeconds(10));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Brush, Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-6")]
    public void Stamps_never_reach_outside_the_mod()
    {
        using var kit = new HostilePathKit();
        kit.SetVictimContent([1, 2, 3]);
        foreach (var rel in new[] { kit.AbsoluteVictim, kit.ClimbToVictim(), "a/..", "../x.mdl", "C:x.mdl", "a.mdl:ads", "a\0.mdl" })
        {
            ModelBackupOrder.NoteChanged(kit.ModRoot, Toggles, rel);
            ModelBackupOrder.NoteEdit(kit.ModRoot, Toggles, rel, [1], [2]);
            Assert.Null(ModelBackupOrder.LaterEdit(kit.ModRoot, Toggles, rel));
        }
        kit.AssertVictimUntouched();
        Assert.False(Directory.Exists(Path.Combine(kit.ModRoot, SidecarDiscoveryService.SidecarSubdir, ModelBackupOrder.EditTimesSubdir)));
    }

    [Theory]
    [Trait("Plan", "EDGE-146-backup-order-7")]
    [InlineData("2 1 2")]
    [InlineData("1 1 2 3")]
    [InlineData("1 -1 2")]
    [InlineData("1 1.5 2")]
    [InlineData("1 ١٢ 2")]
    [InlineData("")]
    [InlineData("1 1")]
    public void Malformed_or_unknown_version_stamp_is_ignored(string line)
    {
        foreach (var culture in new[] { "de-DE", "ar-SA" })
        {
            var was = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            try { Assert.False(ModelBackupOrder.TryParse(line, out _, out _)); }
            finally { CultureInfo.CurrentCulture = was; }
        }
        Assert.True(ModelBackupOrder.TryParse("1 12 34\n", out var b, out var w));
        Assert.Equal((12L, 34L), (b, w));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-7")]
    public void A_forged_stamp_only_ever_refuses()
    {
        Backup(Toggles, T0);
        Backup(Brush, T0.AddSeconds(10));
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        File.WriteAllBytes(ModelPath, [7, 7, 7]);
        Directory.CreateDirectory(Path.GetDirectoryName(StampFile(Brush))!);
        File.WriteAllText(StampFile(Brush), $"1 {T0.AddSeconds(10).Ticks} {T0.AddYears(5).Ticks}");
        Records(Toggles);

        Assert.False(MeshToggleService.Revert(root).Ok);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(ModelPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-12")]
    public void In_turns_partner_is_named_before_an_ordinary_later_feature()
    {
        // Toggles first; hat fitting later (ordinary, first in list order); the brush in turns with toggles.
        Backup(MeshVolumeService.BackupSubdir, T0); Write(Brush, T0.AddSeconds(10), 1);
        Backup(Toggles, T0.AddSeconds(10)); Write(Toggles, T0.AddSeconds(20), 2);
        Write(Brush, T0.AddSeconds(30), 3);
        Backup(HatCompatService.BackupSubdir, T0.AddSeconds(40));

        var later = ModelBackupOrder.LaterEdit(root, Toggles, Rel)!.Value;
        Assert.Equal("the brush", later.Name);
        Assert.True(later.InTurns);
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-15")]
    public void Backslash_and_slash_rels_find_the_same_stamp()
    {
        BrushSwitchBrush();
        Assert.True(ModelBackupOrder.LaterEdit(root, Toggles, Rel.Replace('/', '\\'))!.Value.InTurns);
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-19")]
    public void Time_zone_shifted_restore_ignores_stamps()
    {
        BrushSwitchBrush();
        File.SetLastWriteTimeUtc(BackupFile(Brush), FloorTo(T0, TwoSecondTicks).AddHours(1));
        File.SetLastWriteTimeUtc(BackupFile(Toggles), FloorTo(T0.AddSeconds(10), TwoSecondTicks).AddHours(1));
        Assert.Null(ModelBackupOrder.LaterEdit(root, Toggles, Rel));
        Assert.False(ModelBackupOrder.LaterEdit(root, Brush, Rel)!.Value.InTurns);
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-21")]
    public void Coarse_mode_never_adds_a_refusal()
    {
        // Fx (the toggles' backup) on a whole second: coarse comparisons. For brush stamps on either side of it, a block
        // is reported only when the exact comparison (written > Fx) would also make it.
        var rng = new Random(146);
        var fx = new DateTime(2026, 1, 1, 0, 0, 10, DateTimeKind.Utc);
        for (int i = 0; i < 200; i++)
        {
            try { Directory.Delete(root, true); } catch { }
            Backup(Brush, fx.AddSeconds(-30));
            var written = fx.AddTicks(rng.NextInt64(-40_000_000, 40_000_000));
            Write(Brush, written, 1);
            Backup(Toggles, fx);
            var later = ModelBackupOrder.LaterEdit(root, Toggles, Rel);
            if (later != null) Assert.True(written > fx, $"refused for a stamp at {written:O} not after {fx:O}");
        }
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    [Trait("Plan", "EDGE-146-backup-order-25")]
    [Trait("Plan", "EDGE-146-backup-order-22")]
    public void FirstBlocker_prefers_in_turns_across_files()
    {
        const string other = "chara/equipment/e0001/model/c0201e0001_top.mdl";
        // `other`: an ordinary later brush; Rel: in turns with the brush.
        var otherBackup = Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, Toggles, other.Replace('/', Path.DirectorySeparatorChar));
        var otherBrush = Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, Brush, other.Replace('/', Path.DirectorySeparatorChar));
        foreach (var (p, t) in new[] { (otherBackup, T0), (otherBrush, T0.AddSeconds(5)) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, [1]);
            File.SetLastWriteTimeUtc(p, t);
        }
        BrushSwitchBrush();

        foreach (var order in new[] { new[] { other, Rel }, new[] { Rel, other } })
        {
            var first = ModelBackupOrder.FirstBlocker(root, Toggles, order)!.Value;
            Assert.True(first.InTurns);
            Assert.Equal(Rel, first.Rel);
        }
        Assert.Equal("the brush", ModelBackupOrder.FirstBlocker(root, Toggles, [other])!.Value.Name);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    [Trait("Plan", "EDGE-146-backup-order-25")]
    public void Two_files_in_turns_wins_over_an_earlier_ordinary_blocker_in_the_switches_undo()
    {
        const string other = "chara/equipment/e0001/model/c0201e0001_top.mdl";
        foreach (var (sub, t) in new[] { (Toggles, T0), (Brush, T0.AddSeconds(5)) })
        {
            var p = Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, sub, other.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, [1]);
            File.SetLastWriteTimeUtc(p, t);
        }
        BrushSwitchBrush();
        var dir = Path.Combine(root, SidecarDiscoveryService.SidecarSubdir);
        File.WriteAllText(Path.Combine(dir, MeshToggleService.RecordFile),
            "{\"Items\":[{\"GroupName\":\"Proteus Switches\",\"SetId\":1,\"Slot\":\"dwn\",\"Files\":[\"" + other + "\",\"" + Rel
          + "\"],\"Toggles\":{\"Bow\":\"a\"}}]}");

        var result = MeshToggleService.Revert(root);

        Assert.False(result.Ok);
        Assert.Contains(Rel, result.Message);
        Assert.Contains($"Proteus/{Brush}/{Rel}", result.Message);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    public void In_turns_texts_are_translated()
    {
        static JsonNode Load(string lang)
        {
            using var s = typeof(Proteus.Plugin).Assembly.GetManifestResourceStream($"Proteus.Localization.{lang}.json")!;
            return JsonNode.Parse(s)!;
        }
        var en = Load("en");
        foreach (var key in new[] { "ModelBackups.InTurns.Fmt", "Settings.GearShaders.RowMatcapInTurns.Fmt" })
        {
            var english = en[key]!["message"]!.GetValue<string>();
            var holes = System.Text.RegularExpressions.Regex.Matches(english, @"\{\d\}").Select(m => m.Value).ToList();
            foreach (var lang in new[] { "de", "fr", "es", "ru", "ja", "ko", "zh" })
            {
                var msg = Load(lang)[key]!["message"]!.GetValue<string>();
                Assert.NotEqual(english, msg);
                Assert.All(holes, h => Assert.Contains(h, msg));
            }
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-10")]
    public void Undo_leaves_no_stamp_behind()
    {
        Backup(Toggles, T0); Write(Toggles, T0.AddSeconds(10), 1);
        Records(Toggles);
        var model = File.ReadAllBytes(BackupFile(Toggles));

        Assert.True(MeshToggleService.Revert(root).Ok);

        Assert.Equal(model, File.ReadAllBytes(ModelPath));
        Assert.False(Directory.Exists(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, ModelBackupOrder.EditTimesSubdir)));
    }
}
