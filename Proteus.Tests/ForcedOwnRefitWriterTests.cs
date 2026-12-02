using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#122: the record's GarmentRel (safe only, carried, omitted when null), EditedBy, and the never-waiting read.</summary>
public class ForcedOwnRefitWriterTests : IDisposable
{
    private const string GamePath = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Group = "Body — c0201e6255_top";
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-garmentrel-" + Guid.NewGuid().ToString("N"));

    public ForcedOwnRefitWriterTests()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Test Outfit", "Someone", ""));
    }

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch { /* temp */ }
        GC.SuppressFinalize(this);
    }

    private BodyRetargetWriter.Outcome Save(string option, string? garment, string? fromOption = null)
        => BodyRetargetWriter.Save(root, Group, GamePath, "Rue", "Rue M",
                                   [new BodyRetargetWriter.Refit(option, [1, 2, 3], "M")], fromOption, auto: true,
                                   provenance: new BodyRetargetWriter.Provenance("Rue", "chest/m.mdl",
                                       new Dictionary<string, string> { ["_top"] = "chest/m.mdl" }, GarmentRel: garment));

    private BodyRetargetWriter.Entry Entry(string option)
        => BodyRetargetWriter.ReadRecord(root)!.Options.Single(e => e.Name == option);

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-6")]
    public void Save_RecordsGarmentRel_FromProvenance()
    {
        Assert.True(Save("Rue — M", "size\\m\\top.mdl").Ok);
        Assert.Equal("size/m/top.mdl", Entry("Rue — M").GarmentRel);
    }

    [Theory]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-32")]
    [InlineData("C:/x.mdl")]
    [InlineData("/x.mdl")]
    [InlineData("../x.mdl")]
    [InlineData("a/../../x.mdl")]
    public void GarmentRel_UnsafeIsNotWritten(string unsafeRel)
    {
        Assert.True(Save("Rue — M", unsafeRel).Ok);
        Assert.Null(Entry("Rue — M").GarmentRel);
        Assert.DoesNotContain("x.mdl", File.ReadAllText(Path.Combine(root, "Proteus", BodyRetargetWriter.RecordFile)));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-23")]
    public void GarmentRel_OmittedWhenNull_AndOldRecordsRead()
    {
        Assert.True(Save("Rue — M", null).Ok);
        string recordPath = Path.Combine(root, "Proteus", BodyRetargetWriter.RecordFile);
        Assert.DoesNotContain("GarmentRel", File.ReadAllText(recordPath));
        // A record an older build wrote (no such property at all) reads with it null.
        var file = Entry("Rue — M").File;
        File.WriteAllText(recordPath, $"{{\"Group\":\"{Group}\",\"Options\":[{{\"Group\":\"{Group}\",\"Name\":\"Rue — M\","
                                      + $"\"GamePath\":\"{GamePath}\",\"File\":\"{file}\",\"Auto\":true}}]}}");
        Assert.Null(Entry("Rue — M").GarmentRel);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-22")]
    public void SaveUnderANewOption_KeepsTheOldOne()
    {
        Assert.True(Save("Rue — M", "size/m/top.mdl").Ok);
        Assert.True(Save("Rue — L", "size/m/top.mdl").Ok);
        var names = BodyRetargetWriter.ReadRecord(root)!.Options.Select(e => e.Name).ToList();
        Assert.Contains("Rue — M", names);
        Assert.Contains("Rue — L", names);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-5")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-24")]
    public void RemadeAutoRefit_WithGarmentRel_IsStillUndone()
    {
        Assert.True(Save("Rue — M", "size/m/top.mdl").Ok);
        Assert.True(Save("Rue — M", "size/m/top.mdl").Ok);   // remade in place
        // "Undo for what I'm wearing" takes it out through AutoRefitUndo, the remade entry being an automatic one.
        Assert.NotNull(AutoRefitUndo.Undo(root, GamePath, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
        Assert.DoesNotContain(BodyRetargetWriter.ReadRecord(root)?.Options ?? [], e => e.Name == "Rue — M");
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-9")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-31")]
    public void EditedBy_Backup_NamesTheFeature_NoneGivesNull()
    {
        const string Rel = "Body Retarget/m/top.mdl";
        Assert.Null(ModelBackupOrder.EditedBy(root, Rel));
        foreach (var subdir in ModelBackupOrder.FeatureSubdirs().Where(s => s != Proteus.Services.Matcap.MatcapWriter.BackupSubdir))
        {
            string backup = Path.Combine(root, "Proteus", subdir, Rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.WriteAllBytes(backup, [1]);
            Assert.False(string.IsNullOrEmpty(ModelBackupOrder.EditedBy(root, Rel)));
            File.Delete(backup);
        }
    }

    /// <summary>A matcap backup with no matcap record standing on it no longer applies: it never counts.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-31")]
    public void MatcapBackupNoLongerApplying_IsNotEdited()
    {
        const string Rel = "Body Retarget/m/top.mdl";
        string backup = Path.Combine(root, "Proteus", Proteus.Services.Matcap.MatcapWriter.BackupSubdir, Rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.WriteAllBytes(backup, [1]);
        Assert.False(Proteus.Services.Matcap.MatcapWriter.StillApplies(root, Rel));
        Assert.Null(ModelBackupOrder.EditedBy(root, Rel));
    }

    /// <summary>An option cut from one of ours carries that refit's entry — its GarmentRel with it.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-25")]
    public void RecordCarried_CopiesGarmentRel()
    {
        const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
        Assert.True(Save("Rue — M", "size/m/top.mdl").Ok);
        var legs = BodyRetargetWriter.Save(root, Group, Legs, "Rue", "Rue M", [new BodyRetargetWriter.Refit("Rue — M + L", [4, 5, 6], "L")],
                                           fromOption: "Rue — M", auto: true,
                                           provenance: new BodyRetargetWriter.Provenance("Rue", "legs/l.mdl",
                                               new Dictionary<string, string> { ["_dwn"] = "legs/l.mdl" }, GarmentRel: "size/m/dwn.mdl"));
        Assert.True(legs.Ok);
        var carried = BodyRetargetWriter.ReadRecord(root)!.Options.SingleOrDefault(e => e.Name == "Rue — M + L" && e.GamePath == GamePath);
        Assert.NotNull(carried);
        Assert.Equal("size/m/top.mdl", carried!.GarmentRel);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-29")]
    public void TryReadAllRedirectsNow_MatchesStrictOnAModWithRedirects_AndRefusesABrokenLegacyGroup()
    {
        Assert.True(Save("Rue — M", "size/m/top.mdl").Ok);   // a group with a redirect
        var strict = PenumbraModMeta.TryReadAllRedirects(root)!;
        Assert.NotEmpty(strict);
        Assert.Equal(strict, PenumbraModMeta.TryReadAllRedirectsNow(root));

        string legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, PenumbraModMeta.MetaFile), "{\"FileVersion\":3,\"Name\":\"Old\"}");
        File.WriteAllText(Path.Combine(legacy, "default_mod.json"), "{\"Files\":{}}");
        File.WriteAllText(Path.Combine(legacy, "group_001_size.json"), "{\"Name\":\"Size\",\"Options\":[{\"Na");
        Assert.Null(PenumbraModMeta.TryReadAllRedirectsNow(legacy));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-41")]
    public void EditedBy_StampWithoutBackup_IsNull_AndNeverThrows()
    {
        const string Rel = "Body Retarget/m/top.mdl";
        string stamp = Path.Combine(root, "Proteus", ModelBackupOrder.EditTimesSubdir, MeshVolumeService.BackupSubdir,
                                    Rel.Replace('/', Path.DirectorySeparatorChar) + ".edit");
        Directory.CreateDirectory(Path.GetDirectoryName(stamp)!);
        File.WriteAllText(stamp, "1 0 0");
        Assert.Null(ModelBackupOrder.EditedBy(root, Rel));
        Assert.Null(ModelBackupOrder.EditedBy(Path.Combine(root, "missing"), "../../x.mdl"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-29")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-30")]
    public void TryReadAllRedirectsNow_HeldOrBroken_ReturnsNullWithoutWaiting_AndMatchesStrictOnAGoodMod()
    {
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        Assert.Equal(PenumbraModMeta.TryReadAllRedirects(root)!.Count, PenumbraModMeta.TryReadAllRedirectsNow(root)!.Count);
        using (new FileStream(meta, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var clock = Stopwatch.StartNew();
            Assert.Null(PenumbraModMeta.TryReadAllRedirectsNow(root));
            Assert.True(clock.ElapsedMilliseconds < 200, $"{clock.ElapsedMilliseconds} ms");
        }
        string text = File.ReadAllText(meta);
        File.WriteAllText(meta, text[..(text.Length / 2)]);
        Assert.Null(PenumbraModMeta.TryReadAllRedirectsNow(root));
    }
}
