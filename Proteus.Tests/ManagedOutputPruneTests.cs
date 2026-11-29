using System;
using System.Collections.Generic;
using System.IO;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Content-addressed output leaves every superseded generation behind; the prune collects it without ever deleting a
/// file a live manifest names, one an overlapping composite may be about to publish, or anything outside its folders.
/// </summary>
public sealed class ManagedOutputPruneTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-prune-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 11, 29, 14, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Old = Now.AddMinutes(-10);

    public ManagedOutputPruneTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch { }
    }

    private string Put(string rel, DateTime writeUtc, int bytes = 4)
    {
        var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, writeUtc);
        return path;
    }

    private static HashSet<string> Keep(params string[] rels) => new(rels, StringComparer.OrdinalIgnoreCase);

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-5")]
    public void Deletes_old_unreferenced_files_in_all_four_folders()
    {
        // [AC-shell-content-addressed-5]
        var files = new[]
        {
            Put("textures/ss_a_norm_1111111111111111.tex", Old), Put("materials/ss_a_1111111111111111.mtrl", Old),
            Put("models/secondskin_1_1111111111111111.mdl", Old), Put("vfx/effect_rir_1111111111111111.avfx", Old),
        };
        var report = ManagedOutputPrune.Run(root, Keep(), Now, () => true);
        Assert.Equal(4, report.Deleted);
        foreach (var f in files) Assert.False(File.Exists(f), f);
        Assert.Equal(0, report.FilesLeft);
        Assert.False(report.StoppedEarly);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-5")]
    [Trait("Plan", "EDGE-shell-content-addressed-9")]
    public void Keeps_referenced_and_recent_files()
    {
        // [AC-shell-content-addressed-5] [EDGE-shell-content-addressed-9]
        var named = Put("models/secondskin_1_aaaaaaaaaaaaaaaa.mdl", Old);
        var fresh = Put("models/secondskin_1_bbbbbbbbbbbbbbbb.mdl", Now.AddSeconds(-30));
        var justPast = Put("models/secondskin_1_cccccccccccccccc.mdl", Now - ManagedOutputPrune.Grace);
        var report = ManagedOutputPrune.Run(root, Keep("models/secondskin_1_aaaaaaaaaaaaaaaa.mdl"), Now, () => true);
        Assert.True(File.Exists(named));
        Assert.True(File.Exists(fresh));
        Assert.False(File.Exists(justPast));
        Assert.Equal(1, report.Deleted);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-5")]
    public void Report_counts_the_files_and_bytes_left()
    {
        // [AC-shell-content-addressed-5]
        Put("textures/keep_a.tex", Old, bytes: 10);
        Put("materials/keep_b.mtrl", Now, bytes: 7);
        Put("models/gone.mdl", Old, bytes: 100);
        var report = ManagedOutputPrune.Run(root, Keep("textures/keep_a.tex"), Now, () => true);
        Assert.Equal(1, report.Deleted);
        Assert.Equal(2, report.FilesLeft);
        Assert.Equal(17, report.BytesLeft);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-9")]
    public void Keep_set_matches_backslash_and_case_variants()
    {
        // [EDGE-shell-content-addressed-9] Callers build the keep set with forward slashes; disk case may differ.
        var f = Put("textures/SS_A_NORM_1111111111111111.TEX", Old);
        Assert.False(ManagedOutputPrune.ShouldDelete(@"textures\ss_a_norm_1111111111111111.tex", Old,
                                                     Keep("textures/ss_a_norm_1111111111111111.tex"), Now));
        ManagedOutputPrune.Run(root, Keep("textures/ss_a_norm_1111111111111111.tex"), Now, () => true);
        Assert.True(File.Exists(f));
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-10")]
    public void Stops_deleting_once_another_composite_starts()
    {
        // [EDGE-shell-content-addressed-10] The first delete goes through, then a composite starts.
        for (int i = 0; i < 4; i++) Put($"textures/old_{i}.tex", Old);
        int asked = 0;
        var report = ManagedOutputPrune.Run(root, Keep(), Now, () => asked++ == 0);
        Assert.Equal(1, report.Deleted);
        Assert.Equal(3, report.FilesLeft);
        Assert.True(report.StoppedEarly);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-11")]
    public void Legacy_positional_files_are_collected_once_unreferenced()
    {
        // [EDGE-shell-content-addressed-11]
        var legacy = new[]
        {
            Put("models/secondskin_1.mdl", Old), Put("materials/ss_a.mtrl", Old), Put("textures/ss_a_norm.tex", Old),
            Put("textures/ct_a_0.tex", Old), Put("vfx/effect_rir.avfx", Old),
        };
        var report = ManagedOutputPrune.Run(root, Keep("models/secondskin_1_aaaaaaaaaaaaaaaa.mdl"), Now, () => true);
        Assert.Equal(5, report.Deleted);
        foreach (var f in legacy) Assert.False(File.Exists(f), f);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-12")]
    public void Locked_file_is_skipped_without_throwing()
    {
        // [EDGE-shell-content-addressed-12]
        var held = Put("textures/held.tex", Old);
        var other = Put("textures/other.tex", Old);
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var report = ManagedOutputPrune.Run(root, Keep(), Now, () => true);
            if (OperatingSystem.IsWindows())
            {
                Assert.True(File.Exists(held));
                Assert.Equal(1, report.FilesLeft);
            }
        }
        Assert.False(File.Exists(other));
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-13")]
    public void Never_recurses_or_leaves_the_folder_list()
    {
        // [EDGE-shell-content-addressed-13]
        var survivors = new[]
        {
            Put("models/upstream/x.mdl", Old), Put("meta.json", Old), Put("group_x.json", Old),
            Put("Effects/glow.png", Old), Put("LivePreview/a.tex", Old),
        };
        ManagedOutputPrune.Run(root, Keep(), Now, () => true);
        foreach (var f in survivors) Assert.True(File.Exists(f), f);
    }
}
