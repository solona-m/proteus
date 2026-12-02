using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand, once, after the installed "Slay Ride - by Solona" had its listed sizes regenerated (plan slay-ride-bust-clip,
/// Phase 4): the mod against the snapshot taken just before (<see cref="LocalData.SlayRideBefore"/>, <c>before.json</c>:
/// every file's SHA-256 and the brush record). A size was replaced only by its one redirected <c>.mdl</c>, and only when
/// that refit measured better than the installed one; the replaced brushed sizes' brush entries were retired, their
/// backups moved out of the mod. Everything else is as it was. Read only; skips when the snapshot is not named.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideInstalledSizesDiagnosticTests(ITestOutputHelper o)
{
    private const string Record = "Proteus/meshvolume.json";
    private const string BrushBackups = "Proteus/meshvolume-backup/";
    private const string BrushStamps = "Proteus/edit-times/meshvolume-backup/";

    private static string Mod => LocalData.Path(LocalData.SlayRideMod);

    private static JsonElement Before()
        => JsonDocument.Parse(File.ReadAllText(LocalData.Path(LocalData.SlayRideBefore))).RootElement;

    private static Dictionary<string, string> BeforeFiles()
        => Before().GetProperty("Files").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> NowFiles()
        => Directory.EnumerateFiles(Mod, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(Mod, p).Replace('\\', '/'), Sha, StringComparer.OrdinalIgnoreCase);

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>Each listed size's one redirected model, as the mod's own refit record names it.</summary>
    private static Dictionary<string, string> ListedFiles()
    {
        var options = JsonDocument.Parse(File.ReadAllText(Path.Combine(Mod, "Proteus", "bodyretarget.json")))
            .RootElement.GetProperty("Options").EnumerateArray()
            .ToDictionary(e => e.GetProperty("Name").GetString()!, e => e.GetProperty("File").GetString()!, StringComparer.OrdinalIgnoreCase);
        return SlayRideBustDiagnosticTests.Listed.ToDictionary(l => l.Size, l => options[l.Size], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The listed sizes whose model is not what was installed.</summary>
    private static HashSet<string> Replaced()
    {
        var before = BeforeFiles();
        return ListedFiles().Where(kv => Sha(Path.Combine(Mod, kv.Value)) != before[kv.Value])
            .Select(kv => kv.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The brushed models the snapshot's record names.</summary>
    private static HashSet<string> Brushed()
        => Names(Before().GetProperty("MeshVolume"), "Files").ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string[] Names(JsonElement record, string property)
        => record.TryGetProperty(property, out var p)
            ? p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(e => e.GetString()!).ToArray()
                : p.EnumerateObject().Select(e => e.Name).ToArray()
            : [];

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideBefore)]
    [Trait("Plan", "AC-slay-ride-bust-clip-2")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-19")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-21")]
    public void Listed_installed_sizes_are_within_their_bar()
    {
        // [AC-slay-ride-bust-clip-2] [EDGE-slay-ride-bust-clip-21] A replaced size meets its bar; one left out is
        // byte-identical to the snapshot (printed, so the report can say why). [EDGE-slay-ride-bust-clip-19] Something was
        // replaced: a remake that wrote the same bytes would have replaced nothing.
        var files = ListedFiles();
        var replaced = Replaced();
        var failures = new List<string>();
        foreach (var (size, bar, over) in SlayRideBustDiagnosticTests.Listed)
        {
            var scan = NippleClipMeasure.BustScan(ModelPartReader.Read(File.ReadAllBytes(Path.Combine(Mod, files[size])))!,
                SlayRideBustScanDiagnosticTests.Bodice);
            bool isNew = replaced.Contains(files[size]);
            o.WriteLine($"{size}: {(isNew ? "replaced" : "left as installed")}, {scan.Worst * 1000:F3} mm, {scan.Over1mm} points > 1 mm");
            if (isNew && (scan.Worst * 1000f >= bar + 0.05f || scan.Over1mm > over)) failures.Add($"{size}: {scan}");
        }
        Assert.True(replaced.Count > 0, "no listed size was replaced");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideBefore)]
    [Trait("Plan", "AC-slay-ride-bust-clip-2")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-27")]
    public void Everything_else_is_unchanged()
    {
        // [AC-slay-ride-bust-clip-2] [EDGE-slay-ride-bust-clip-27] Every file but the replaced models, the brush record and
        // the retired backups is byte-identical, and no file was added: each size folder holds what it held.
        var before = BeforeFiles();
        var now = NowFiles();
        var replaced = Replaced();
        var retiredRels = replaced.Where(Brushed().Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        foreach (var rel in now.Keys.Where(k => !before.ContainsKey(k)))
            failures.Add($"added: {rel}");
        foreach (var (rel, sha) in before)
        {
            if (replaced.Contains(rel) || rel.Equals(Record, StringComparison.OrdinalIgnoreCase)) continue;
            // A retired size's brush backup left the mod, and with it the brush's edit stamp for it.
            bool retired = (rel.StartsWith(BrushBackups, StringComparison.OrdinalIgnoreCase)
                            && retiredRels.Contains(rel[BrushBackups.Length..]))
                           || (rel.StartsWith(BrushStamps, StringComparison.OrdinalIgnoreCase) && rel.EndsWith(".edit", StringComparison.OrdinalIgnoreCase)
                               && retiredRels.Contains(rel[BrushStamps.Length..^".edit".Length]));
            if (retired) continue;
            if (!now.TryGetValue(rel, out var shaNow)) failures.Add($"gone: {rel}");
            else if (shaNow != sha) failures.Add($"changed: {rel}");
        }
        o.WriteLine($"{before.Count} files before, {now.Count} now, {replaced.Count} models replaced");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideBefore)]
    [Trait("Plan", "AC-slay-ride-bust-clip-2")]
    public void Brush_record_lost_only_the_replaced_sizes()
    {
        // [AC-slay-ride-bust-clip-2] The brush record is the old one less the replaced sizes' entries (Files, Versions,
        // Worst); none of their backups is left in the mod, and every other backup still is.
        var replaced = Replaced();
        var was = Before().GetProperty("MeshVolume");
        var path = Path.Combine(Mod, "Proteus", "meshvolume.json");
        JsonElement? now = File.Exists(path) ? JsonDocument.Parse(File.ReadAllText(path)).RootElement : null;
        // The old record, every value of it, less the replaced sizes' entries; no record at all when nothing is left.
        var expected = JsonNode.Parse(was.GetRawText())!.AsObject();
        foreach (var (_, value) in expected)
        {
            if (value is JsonArray files)
                foreach (var f in files.Where(f => replaced.Contains(f!.GetValue<string>())).ToList()) files.Remove(f);
            else if (value is JsonObject entries)
                foreach (var key in entries.Select(e => e.Key).Where(replaced.Contains).ToList()) entries.Remove(key);
        }
        if (now is { } r)
            Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(r.GetRawText())),
                $"record now: {r.GetRawText()} expected: {expected.ToJsonString()}");
        else
            Assert.True(Names(was, "Files").All(replaced.Contains), "the record is gone with entries still to keep");
        foreach (var rel in Names(was, "Files"))
        {
            bool kept = File.Exists(Path.Combine(Mod, BrushBackups + rel));
            Assert.True(kept != replaced.Contains(rel), $"{rel}: backup {(kept ? "still in" : "gone from")} the mod");
        }
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideBefore)]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-24")]
    public void No_size_backed_up_by_another_feature_was_replaced()
    {
        // [EDGE-slay-ride-bust-clip-24] No replaced model is backed up by any feature but the brush, whose Undo would put
        // the old file back over the new one.
        var before = BeforeFiles();
        foreach (var rel in Replaced())
            foreach (var subdir in ModelBackupOrder.FeatureSubdirs().Where(s => s != "meshvolume-backup"))
                Assert.False(before.ContainsKey($"Proteus/{subdir}/{rel}"), $"{rel} is backed up under {subdir}");
        // An unbrushed listed size backed up by any feature, the brush's folder included, was left out.
        var brushed = Brushed();
        foreach (var rel in Replaced().Where(r => before.ContainsKey(BrushBackups + r)))
            Assert.True(brushed.Contains(rel), $"{rel} has a brush backup but no brush record");
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideBefore, LocalData.SlayRidePhase4Backup)]
    [Trait("Plan", "AC-slay-ride-bust-clip-2")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-21")]
    public void Every_replaced_size_measures_better_than_it_was()
    {
        // [AC-slay-ride-bust-clip-2] [EDGE-slay-ride-bust-clip-21] A size is replaced only when its new refit measures
        // better than the installed one: against the model backed up just before, the skin stands less deep through the
        // bodice and no more points stand more than 1 mm through.
        var backup = LocalData.Path(LocalData.SlayRidePhase4Backup);
        var failures = new List<string>();
        foreach (var rel in Replaced())
        {
            var now = NippleClipMeasure.BustScan(ModelPartReader.Read(File.ReadAllBytes(Path.Combine(Mod, rel)))!, SlayRideBustScanDiagnosticTests.Bodice);
            var was = NippleClipMeasure.BustScan(ModelPartReader.Read(File.ReadAllBytes(Path.Combine(backup, rel)))!, SlayRideBustScanDiagnosticTests.Bodice);
            o.WriteLine($"{rel}: {was.Worst * 1000:F3} -> {now.Worst * 1000:F3} mm, {was.Over1mm} -> {now.Over1mm} points > 1 mm");
            if (now.Worst >= was.Worst || now.Over1mm > was.Over1mm) failures.Add($"{rel}: {was} -> {now}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
