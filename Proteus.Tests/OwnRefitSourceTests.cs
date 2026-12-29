using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using Why = Proteus.Services.OwnRefitSource.Why;

namespace Proteus.Tests;

/// <summary>#122: tracing a worn own refit back to the author's file it was cut from, over temp mod folders.</summary>
public class OwnRefitSourceTests : IDisposable
{
    private const string Path0 = "chara/equipment/e0231/model/c0201e0231_top.mdl";
    private const string RefitRel = "Body Retarget/rue m/c0201e0231_top.mdl";
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-ownrefit-" + Guid.NewGuid().ToString("N"), "Test Mod");
    private readonly Dictionary<string, List<string>> before = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> held = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<string>>? ticked;

    public OwnRefitSourceTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch { /* temp */ }
        GC.SuppressFinalize(this);
    }

    private void File_(string rel, byte b = 1)
    {
        string full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [b]);
    }

    /// <summary>A v4 manifest: default data and groups, each group (name, type, options (name, files)).</summary>
    private void Meta(Dictionary<string, string>? defaults, string author = "someone",
                      params (string Name, string Type, (string Name, Dictionary<string, string> Files)[] Options)[] groups)
    {
        var g = new JsonArray();
        foreach (var (name, type, options) in groups)
        {
            var opts = new JsonArray();
            foreach (var (on, files) in options)
            {
                var f = new JsonObject();
                foreach (var (k, v) in files) f[k] = v;
                opts.Add(new JsonObject { ["Name"] = on, ["Files"] = f, ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray() });
            }
            g.Add(new JsonObject { ["Name"] = name, ["Type"] = type, ["Priority"] = 0, ["Options"] = opts });
        }
        var d = new JsonObject();
        foreach (var (k, v) in defaults ?? []) d[k] = v;
        var meta = new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = "Test Mod", ["Author"] = author, ["Version"] = "1",
            ["DefaultData"] = new JsonObject { ["Files"] = d, ["Manipulations"] = new JsonArray() }, ["Groups"] = g,
        };
        File.WriteAllText(Path.Combine(root, "meta.json"), meta.ToJsonString());
    }

    private static Dictionary<string, string> At(string rel) => new() { [Path0] = rel };

    /// <summary>The record with one entry for the refit.</summary>
    private void Record(string group, bool inAuthorGroup, string option = "Rue — M", bool auto = true, string? garment = null,
                        string file = RefitRel, string gamePath = Path0, string? sourceDir = null)
    {
        var entry = new JsonObject
        {
            ["Group"] = group, ["InAuthorGroup"] = inAuthorGroup, ["Name"] = option, ["GamePath"] = gamePath, ["File"] = file,
            ["BodyMod"] = "Rue", ["From"] = "x", ["To"] = "y", ["Auto"] = auto, ["FromGame"] = false,
            ["SourceDir"] = sourceDir,
        };
        if (garment != null) entry["GarmentRel"] = garment;
        var record = new JsonObject { ["Group"] = inAuthorGroup ? "" : group, ["Options"] = new JsonArray(entry) };
        Directory.CreateDirectory(Path.Combine(root, "Proteus"));
        File.WriteAllText(Path.Combine(root, "Proteus", BodyRetargetWriter.RecordFile), record.ToJsonString());
        File_(file, 9);
    }

    private (OwnRefitSource.Source? Source, Why Why, string? Feature) Resolve(string ownRel = RefitRel)
        => OwnRefitSource.Resolve(root, Path0, ownRel, before, held, ticked);

    private void Before(string group, params string[] options) => before["Test Mod|" + group] = [.. options];

    /// <summary>An author single group "Size" (S, M) with our refit option beside them; M ticked before.</summary>
    private void AuthorSizes(string type = "Single")
    {
        File_("size/s/top.mdl");
        File_("size/m/top.mdl");
        Meta(null, "someone", ("Size", type, [("S", At("size/s/top.mdl")), ("M", At("size/m/top.mdl")), ("Rue — M", At(RefitRel))]));
        Record("Size", inAuthorGroup: true);
        Before("Size", "M");
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-1")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-1")]
    public void AuthorGroupRefit_ResolvesToTheBeforeOptionsFile()
    {
        AuthorSizes();
        var (src, why, _) = Resolve();
        Assert.Equal(Why.Found, why);
        Assert.Equal("size/m/top.mdl", src!.Rel);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "size", "m", "top.mdl")), Path.GetFullPath(src.Full));
        Assert.Equal("Size", src.Group);
        Assert.Equal("Rue — M", src.OwnOption);
        Assert.Equal("M", src.AuthorOption);
        Assert.Equal(["M"], src.BackTo);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-6")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-6")]
    public void GarmentRel_WinsOverAStaleBefore()
    {
        AuthorSizes();
        Record("Size", inAuthorGroup: true, garment: "size/s/top.mdl");
        Assert.Equal("size/s/top.mdl", Resolve().Source!.Rel);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-7")]
    public void HeldBefore_IsUsedBeforeBefore()
    {
        AuthorSizes();
        held["Test Mod|Size"] = ["S"];
        Assert.Equal("size/s/top.mdl", Resolve().Source!.Rel);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-8")]
    public void MultiGroup_OneServingOption_Resolves_TwoServingFiles_IsAmbiguous()
    {
        File_("choker.mdl");
        File_("size/m/top.mdl");
        File_("size/s/top.mdl");
        Meta(null, "someone", ("Bits", "Multi", [("M", At("size/m/top.mdl")), ("Choker", new() { ["chara/accessory/a0001/model/c0201a0001_nek.mdl"] = "choker.mdl" }),
                                                 ("S", At("size/s/top.mdl")), ("Rue — M", At(RefitRel))]));
        Record("Bits", inAuthorGroup: true);
        Before("Bits", "M", "Choker");
        Assert.Equal("size/m/top.mdl", Resolve().Source!.Rel);
        Before("Bits", "M", "S");
        Assert.Equal(Why.Ambiguous, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-9")]
    public void BeforeOptionGone_IsNoAuthorFile()
    {
        AuthorSizes();
        Before("Size", "XL");
        Assert.Equal(Why.NoAuthorFile, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-10")]
    public void GarmentRelDeletedOrUnserved_FallsBackToBefore_NothingElse_IsNoAuthorFile()
    {
        AuthorSizes();
        Record("Size", inAuthorGroup: true, garment: "size/gone/top.mdl");
        Assert.Equal("size/m/top.mdl", Resolve().Source!.Rel);
        File.Delete(Path.Combine(root, "size", "m", "top.mdl"));
        Assert.Equal(Why.NoAuthorFile, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-11")]
    public void OwnGroup_DefaultData_TickedOption_TwoTickedFiles()
    {
        File_("base/top.mdl");
        File_("alt/top.mdl");
        File_("alt2/top.mdl");
        Meta(At("base/top.mdl"), "someone",
             ("Style", "Multi", [("Alt", At("alt/top.mdl")), ("Alt2", At("alt2/top.mdl"))]),
             ("Body — c0201e0231_top", "Single", [(BodyRetargetWriter.OriginalOption, new()), ("Rue — M", At(RefitRel))]));
        Record("Body — c0201e0231_top", inAuthorGroup: false);
        var (src, why, _) = Resolve();
        Assert.Equal(Why.Found, why);
        Assert.Equal("base/top.mdl", src!.Rel);
        Assert.Equal([BodyRetargetWriter.OriginalOption], src.BackTo);   // OwnGroup_BackToIsOriginal
        ticked = new(StringComparer.OrdinalIgnoreCase) { ["Style"] = ["Alt"] };
        Assert.Equal("alt/top.mdl", Resolve().Source!.Rel);
        ticked["Style"] = ["Alt", "Alt2"];
        Assert.Equal(Why.Ambiguous, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-12")]
    public void RedirectOutsideTheModOrIntoBodyRetarget_IsNeverUsed()
    {
        string outside = Path.Combine(Path.GetDirectoryName(root)!, "outside.mdl");
        File.WriteAllBytes(outside, [1]);
        Meta(null, "someone", ("Size", "Multi", [("Up", At("../outside.mdl")), ("Rooted", At(outside.Replace('\\', '/'))),
                                                 ("Slash", At("/outside.mdl")), ("Ours", At("Body Retarget/other.mdl")),
                                                 ("Rue — M", At(RefitRel))]));
        File_("Body Retarget/other.mdl");
        Record("Size", inAuthorGroup: true);
        Before("Size", "Up", "Rooted", "Slash", "Ours");
        var (src, why, _) = Resolve();
        Assert.Null(src);
        Assert.Equal(Why.UnsafePath, why);
    }

    [Theory]
    [Trait("Plan", "AC-body-size-ease-11")]
    [InlineData(null)]
    [InlineData("Rue")]
    public void A_size_made_by_hand_is_traced_as_an_automatic_one_is(string? sourceDir)
    {
        AuthorSizes();
        before.Clear();
        Record("Size", inAuthorGroup: true, auto: false, sourceDir: sourceDir);
        Assert.Equal(Why.NoBefore, Resolve().Why);   // the author's file is not recorded, nor what was ticked before
        Before("Size", "M");
        var (src, why, _) = Resolve();
        Assert.Equal(Why.Found, why);
        Assert.Equal("M", src!.AuthorOption);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-14")]
    public void RaciallyBakedRefit_IsNoAuthorFile()
    {
        const string Miqo = "chara/equipment/e0231/model/c1801e0231_top.mdl";
        File_("size/m/top.mdl");
        Meta(null, "someone", ("Size", "Single", [("M", At("size/m/top.mdl")), ("Rue — M", new() { [Miqo] = RefitRel })]));
        Record("Size", inAuthorGroup: true, gamePath: Miqo);
        Before("Size", "M");
        Assert.Equal(Why.NoAuthorFile, OwnRefitSource.Resolve(root, Miqo, RefitRel, before, held, null).Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-15")]
    public void ProteusMadeMod_IsProteusMod()
    {
        AuthorSizes();
        Meta(null, "Proteus", ("Size", "Single", [("Rue — M", At(RefitRel))]));
        Assert.Equal(Why.ProteusMod, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-16")]
    public void UnrecordedBodyRetargetFile_IsUnrecorded()
    {
        AuthorSizes();
        Assert.Equal(Why.Unrecorded, Resolve("Body Retarget/elsewhere.mdl").Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-42")]
    public void AuthorGroup_SourceFromDefaultData_BackToIsBefore_NeverOriginal()
    {
        File_("base/top.mdl");
        File_("size/m/top.mdl");
        Meta(At("base/top.mdl"), "someone", ("Fit", "Multi", [("Loose", new() { ["x.mdl"] = "size/m/top.mdl" }), ("Rue — M", At(RefitRel))]));
        Record("Fit", inAuthorGroup: true, garment: "base/top.mdl");
        Before("Fit", "Loose");
        var (src, why, _) = Resolve();
        Assert.Equal(Why.Found, why);
        Assert.Null(src!.AuthorOption);
        Assert.Equal(["Loose"], src.BackTo);
        Assert.DoesNotContain(BodyRetargetWriter.OriginalOption, src.BackTo);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-42")]
    public void AuthorGroup_NoBefore_And_SingleChoiceTwoBefore_AreNoSourceOption()
    {
        File_("base/top.mdl");
        File_("a/belt.mdl");
        File_("b/belt.mdl");
        // A and B publish other files at other paths: neither is the author option of the default-data garment.
        Meta(At("base/top.mdl"), "someone", ("Fit", "Single", [("A", new() { ["x.mdl"] = "a/belt.mdl" }), ("B", new() { ["y.mdl"] = "b/belt.mdl" }),
                                                                 ("Rue — M", At(RefitRel))]));
        Record("Fit", inAuthorGroup: true, garment: "base/top.mdl");
        Before("Fit");
        Assert.Equal(Why.NoSourceOption, Resolve().Why);
        Before("Fit", "A", "B");
        Assert.Equal(Why.NoSourceOption, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-42")]
    public void AuthorGroup_NoBeforeAtAll_IsNoBefore()
    {
        AuthorSizes();
        before.Clear();
        Assert.Equal(Why.NoBefore, Resolve().Why);
    }

    [Theory]
    [Trait("Plan", "AC-gh122-forced-own-refit-9")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-31")]
    [MemberData(nameof(Features))]
    public void EditedByAnotherFeature_IsEdited(string subdir)
    {
        AuthorSizes();
        File_($"Proteus/{subdir}/{RefitRel}");
        var (src, why, feature) = Resolve();
        if (subdir == Proteus.Services.Matcap.MatcapWriter.BackupSubdir && feature == null)
        {
            Assert.Equal(Why.Found, why);   // a matcap backup no longer applying never counts
            return;
        }
        Assert.Null(src);
        Assert.Equal(Why.Edited, why);
        Assert.False(string.IsNullOrEmpty(feature));
    }

    public static IEnumerable<object[]> Features() => ModelBackupOrder.FeatureSubdirs().Select(s => new object[] { s });

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-41")]
    public void StampWithoutBackup_IsNotEdited_LeftoverStampAfterUndo_DoesNotBlock()
    {
        AuthorSizes();
        File_($"Proteus/{ModelBackupOrder.EditTimesSubdir}/{MeshVolumeService.BackupSubdir}/{RefitRel}.edit");
        Assert.Equal(Why.Found, Resolve().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-29")]
    public void Broken_HalfWritten_Garbage_Missing_AreUnreadable_AndNeverThrow()
    {
        AuthorSizes();
        string meta = File.ReadAllText(Path.Combine(root, "meta.json"));
        File.WriteAllText(Path.Combine(root, "meta.json"), meta[..(meta.Length / 2)]);
        Assert.Equal(Why.Unreadable, Resolve().Why);
        File.WriteAllText(Path.Combine(root, "meta.json"), meta);
        File.WriteAllText(Path.Combine(root, "Proteus", BodyRetargetWriter.RecordFile), "{garbage");
        Assert.Equal(Why.Unreadable, Resolve().Why);
        var gone = OwnRefitSource.Resolve(Path.Combine(root, "nope"), Path0, RefitRel, before, held, null);
        Assert.Null(gone.Source);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-30")]
    public void HeldManifest_IsUnreadable_WithoutWaiting()
    {
        AuthorSizes();
        using var hold = new FileStream(Path.Combine(root, "meta.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        var clock = Stopwatch.StartNew();
        var (_, why, _) = Resolve();
        Assert.True(clock.ElapsedMilliseconds < 200, $"{clock.ElapsedMilliseconds} ms");
        Assert.NotEqual(Why.Found, why);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-25")]
    public void PairOption_EachPieceResolvesItsOwnFile()
    {
        const string Legs = "chara/equipment/e0231/model/c0201e0231_dwn.mdl";
        const string RefitLegs = "Body Retarget/rue m/c0201e0231_dwn.mdl";
        File_("pair/m/top.mdl");
        File_("pair/m/dwn.mdl");
        Meta(null, "someone", ("Size", "Single", [("M", new() { [Path0] = "pair/m/top.mdl", [Legs] = "pair/m/dwn.mdl" }),
                                                  ("Rue — M", new() { [Path0] = RefitRel, [Legs] = RefitLegs })]));
        Record("Size", inAuthorGroup: true);
        var rec = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "Proteus", BodyRetargetWriter.RecordFile)))!;
        var legs = rec["Options"]![0]!.DeepClone();
        legs["GamePath"] = Legs;
        legs["File"] = RefitLegs;
        rec["Options"]!.AsArray().Add(legs);
        File.WriteAllText(Path.Combine(root, "Proteus", BodyRetargetWriter.RecordFile), rec.ToJsonString());
        File_(RefitLegs);
        Before("Size", "M");
        Assert.Equal("pair/m/top.mdl", Resolve().Source!.Rel);
        Assert.Equal("pair/m/dwn.mdl", OwnRefitSource.Resolve(root, Legs, RefitLegs, before, held, null).Source!.Rel);
    }

    [Theory]
    [Trait("Plan", "AC-gh122-forced-own-refit-7")]
    [MemberData(nameof(Whys))]
    public void EveryWhy_HasItsDocumentedCode(int value)
    {
        string code = OwnRefitSource.Code((Why)value);
        Assert.Matches("^[a-z]+(-[a-z]+)*$", code);
        string doc = File.ReadAllText(Path.Combine(ProteusDir(), "..", "docs", "agent-rules", "adversarial-qa.md"));
        Assert.Contains($"`{code}`", doc);
    }

    public static IEnumerable<object[]> Whys() => Enum.GetValues<Why>().Where(w => w != Why.Found).Select(w => new object[] { (int)w });

    private static string ProteusDir([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-21")]
    public void Resolve_WritesNothing()
    {
        AuthorSizes();
        string Snapshot() => string.Join("\n", Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order()
            .Select(f => $"{f}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f).Ticks}"));
        string was = Snapshot();
        Resolve();
        Assert.Equal(was, Snapshot());
    }
}
