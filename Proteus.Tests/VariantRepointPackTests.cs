extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using static Proteus.Services.VariantRepointPlan;
using static Proteus.Tests.VariantRepointTestKit;
using PackReadLimits = RefitCli::Proteus.Refit.PackReadLimits;
using RefitProgram = RefitCli::Proteus.Refit.Program;
using VariantRepointCommand = RefitCli::Proteus.Refit.VariantRepointCommand;

namespace Proteus.Tests;

/// <summary>
/// Refit's <c>--variant-repoint</c> on synthetic packs: kit mods zipped as .pmp, the game's IMC served through the
/// command's <c>openGame</c> seam. SENSITIVE: the command runs the Gear variants writer on a temp extraction.
/// </summary>
public sealed class VariantRepointPackTests : IDisposable
{
    private readonly VariantRepointTestKit kit = new();
    private readonly string dir = Directory.CreateTempSubdirectory("proteus-vr-pack-").FullName;
    private int opens;

    public void Dispose()
    {
        kit.Dispose();
        try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private string P(string name) => Path.Combine(dir, name);

    private Func<string, byte[]?> KitGame(string _)
    {
        opens++;
        return p => kit.Game.TryGetValue(p, out var b) ? b : null;
    }

    private static string Required(Dictionary<string, string> opts, string key)
        => opts.TryGetValue(key, out var v) && v.Length > 0 ? v : throw new RefitProgram.UsageException($"--{key} is required.");

    private (int Code, string Out, string Err) Run(string pack, string output, string? declines = null,
                                                   PackReadLimits? limits = null,
                                                   Func<string, Func<string, byte[]?>>? game = null)
    {
        var opts = new Dictionary<string, string> { ["variant-repoint"] = pack, ["game"] = dir, ["out"] = output };
        if (declines != null) opts["declines"] = declines;
        var o = new StringWriter();
        var e = new StringWriter();
        int code;
        try { code = VariantRepointCommand.Run(opts, Required, o, e, game ?? KitGame, limits); }
        catch (RefitProgram.UsageException ex) { e.WriteLine(ex.Message); code = 2; }
        return (code, o.ToString(), e.ToString());
    }

    private static (int Code, string Out, string Err) Dispatch(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = RefitProgram.Dispatch(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static JsonElement Report(string stdout) => JsonDocument.Parse(stdout).RootElement;

    private static List<int> Ints(JsonElement a) => a.EnumerateArray().Select(x => x.GetInt32()).ToList();

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>A pack of the kit mod, run once: (exit, report, the output unpacked as an installed mod).</summary>
    private (int Code, JsonElement Report, string Installed) Fix(string modRoot, string name, string? declines = null)
    {
        Pack(modRoot, P(name + ".pmp"));
        var (code, o, e) = Run(P(name + ".pmp"), P(name + "-fixed.pmp"), declines);
        Assert.True(code == 0, o + e);
        return (code, Report(o), kit.Unpack(P(name + "-fixed.pmp"), name + "-installed"));
    }

    /// <summary>The standard IMC: variants 0–4 use folders 1, 1, 2, 2, 3.</summary>
    private void StandardImc() => kit.Imc(Top, E(1), E(1), E(2), E(2), E(3));

    private static Dictionary<string, string> TopModel(params (int Folder, string Name)[] mats)
    {
        var d = new Dictionary<string, string> { [ModelPath(Top)] = "top.mdl" };
        foreach (var (f, n) in mats) d[MaterialPath(Top, f, n)] = $"top_{n}.mtrl";
        return d;
    }

    /// <summary>Set the declared uncompressed size of one entry (central and local headers) to <paramref name="size"/>.</summary>
    private static void PatchDeclaredSize(string zipPath, string entryName, uint size)
    {
        var b = File.ReadAllBytes(zipPath);
        bool hit = false;
        for (int i = 0; i + 46 <= b.Length; i++)
        {
            if (BitConverter.ToUInt32(b, i) != 0x02014b50) continue;
            int nameLen = BitConverter.ToUInt16(b, i + 28);
            if (i + 46 + nameLen > b.Length || Encoding.UTF8.GetString(b, i + 46, nameLen) != entryName) continue;
            BitConverter.TryWriteBytes(b.AsSpan(i + 24), size);
            int local = (int)BitConverter.ToUInt32(b, i + 42);
            BitConverter.TryWriteBytes(b.AsSpan(local + 22), size);
            hit = true;
        }
        Assert.True(hit, entryName);
        File.WriteAllBytes(zipPath, b);
    }

    private static void Zip(string path, params (string Name, byte[] Bytes)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (n, bytes) in entries)
            using (var s = zip.CreateEntry(n).Open()) s.Write(bytes);
    }

    private static byte[] U(string s) => Encoding.UTF8.GetBytes(s);

    // ── AC-1: the copies ────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-1")]
    public void Pack_OneFolder_CopiesToEveryImcFolder()
    {
        StandardImc();
        var (_, report, installed) = Fix(kit.Dress("Top", Top), "top");
        var files = FilesOf(installed, Default);
        Assert.Equal("top_a.mtrl", files[MaterialPath(Top, 2)]);
        Assert.Equal("top_a.mtrl", files[MaterialPath(Top, 3)]);
        Assert.True(report.GetProperty("changed").GetBoolean());
        var w = Assert.Single(report.GetProperty("written").EnumerateArray());
        Assert.Equal(Top.Label, w.GetProperty("item").GetString());
        Assert.Equal(1, w.GetProperty("from").GetInt32());
        Assert.Equal([2, 3], Ints(w.GetProperty("folders")));
        Assert.Equal([2, 3, 4], Ints(w.GetProperty("variants")));
        Assert.Equal(2, w.GetProperty("copies").GetInt32());
        Assert.Empty(report.GetProperty("left").EnumerateArray());
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-1")]
    public void Pack_OnlyFilesChange()
    {
        StandardImc();
        var mod = kit.Dress("Top", Top);
        var before = Manifest(mod);
        var (_, _, installed) = Fix(mod, "top");
        var after = Manifest(installed);
        var dd = after["DefaultData"]!["Files"]!.AsObject();
        Assert.True(dd.Remove(MaterialPath(Top, 2)));
        Assert.True(dd.Remove(MaterialPath(Top, 3)));
        Assert.True(JsonNode.DeepEquals(before, after), after.ToJsonString());
    }

    // ── AC-2: the record, and the in-game feature agreeing ──────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-2")]
    public void Pack_RecordNamesExactlyTheCopies()
    {
        StandardImc();
        var (_, _, installed) = Fix(kit.Dress("Top", Top), "top");
        var r = VariantRepointWriter.ReadRecord(installed)!;
        Assert.Equal(2, r.Version);
        var e = Assert.Single(r.Items);
        Assert.False(e.Pending);
        Assert.Equal(1, e.MaterialId);
        Assert.Equal(new[] { MaterialPath(Top, 2), MaterialPath(Top, 3) }.Order(),
                     e.Redirects.Select(x => x.GamePath).Order());
        Assert.All(e.Redirects, x => { Assert.Equal("top_a.mtrl", x.File); Assert.True(x.Container.Ref.IsDefault); });
        Assert.Equal(VariantRepointPlan.Fingerprint(installed, r.AllCopies()), r.Fingerprint);
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-2")]
    public void Pack_InstalledCopy_InGameAgrees()
    {
        StandardImc();
        var mod = kit.Dress("Top", Top);
        var before = FilesOf(mod, Default);
        var (_, _, installed) = Fix(mod, "top");
        kit.Priority.Remove(mod);   // the installed copy alone, as Penumbra has it
        var plan = kit.Plan([kit.Worn(Top, 2, installed), kit.Worn(Top, 4, installed)]);
        Assert.Empty(plan.PerMod);
        Assert.Empty(plan.Left);
        var undone = VariantRepointWriter.UndoItem(installed, Top, decline: false, out int removed, out _, out _);
        Assert.Equal(VariantRepointWriter.Undone.Removed, undone);
        Assert.Equal(2, removed);
        Assert.Equal(before.OrderBy(k => k.Key), FilesOf(installed, Default).OrderBy(k => k.Key));
    }

    // ── AC-3: nothing set on purpose overridden ─────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-3")]
    [Trait("Plan", "EDGE-refit-variant-repoint-1")]
    public void Pack_SeveralFolders_LeftUnchanged()
    {
        StandardImc();
        Pack(kit.Mod("Top", TopModel((1, "a"), (2, "a"))), P("in.pmp"));
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 0, o + e);
        var r = Report(o);
        Assert.False(r.GetProperty("changed").GetBoolean());
        var l = Assert.Single(r.GetProperty("left").EnumerateArray());
        Assert.Equal("several-variants", l.GetProperty("reason").GetString());
        Assert.Equal(File.ReadAllBytes(P("in.pmp")), File.ReadAllBytes(P("out.pmp")));
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-3")]
    [Trait("Plan", "EDGE-refit-variant-repoint-19")]
    public void Pack_ExistingKeyNeverReplaced_OnlyAddedKeysRecorded()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var (_, _, first) = Fix(kit.Mod("Top", TopModel((1, "a"), (1, "b"))), "top");
        // Someone repoints our a-copy at v0002: theirs now, never replaced; the next run copies only what is missing.
        EditFiles(first, f => f[MaterialPath(Top, 2, "a")] = "other.mtrl");
        kit.Imc(Top, E(1), E(1), E(2), E(3));
        var (_, report, second) = Fix(first, "again");
        var files = FilesOf(second, Default);
        Assert.Equal("other.mtrl", files[MaterialPath(Top, 2, "a")]);
        Assert.Equal("top_a.mtrl", files[MaterialPath(Top, 3, "a")]);
        Assert.Equal("top_b.mtrl", files[MaterialPath(Top, 3, "b")]);
        var w = Assert.Single(report.GetProperty("written").EnumerateArray());
        Assert.Equal([3], Ints(w.GetProperty("folders")));
        var entry = Assert.Single(VariantRepointWriter.ReadRecord(second)!.Items);
        Assert.DoesNotContain(entry.Redirects, x => PenumbraModMeta.SameFile(x.GamePath, MaterialPath(Top, 2, "a")));
        Assert.Contains(entry.Released, x => PenumbraModMeta.SameFile(x.GamePath, MaterialPath(Top, 2, "a")));
        Assert.Equal(3, entry.Redirects.Count);
    }

    // ── AC-4: the input never written; usage and failures ───────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-4")]
    public void Pack_InputNeverWritten()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        var hash = Hash(P("in.pmp"));
        var time = File.GetLastWriteTimeUtc(P("in.pmp"));
        Assert.Equal(0, Run(P("in.pmp"), P("out.pmp")).Code);
        Assert.Equal(1, Run(P("in.pmp"), P("out2.pmp"), game: _ => throw new IOException("no game")).Code);
        Assert.Equal(hash, Hash(P("in.pmp")));
        Assert.Equal(time, File.GetLastWriteTimeUtc(P("in.pmp")));
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-4")]
    [Trait("Plan", "EDGE-refit-variant-repoint-15")]
    public void Pack_OutIsInput_Exit2()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        var hash = Hash(P("in.pmp"));
        foreach (var same in new[] { P("in.pmp"), P("in.pmp").ToUpperInvariant(), P("in.pmp").Replace('\\', '/') })
            Assert.Equal(2, Dispatch("--variant-repoint", P("in.pmp"), "--game", dir, "--out", same).Code);
        Assert.Equal(hash, Hash(P("in.pmp")));
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-4")]
    [Trait("Plan", "EDGE-refit-variant-repoint-15")]
    public void Pack_UnknownOrMissingOption_Exit2()
    {
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        Assert.Equal(2, Dispatch("--variant-repoint", P("in.pmp"), "--game", dir, "--out", P("o.pmp"), "--race", "c0201").Code);
        Assert.Equal(2, Dispatch("--variant-repoint", P("in.pmp"), "--out", P("o.pmp")).Code);
        Assert.Equal(2, Dispatch("--variant-repoint", P("in.pmp"), "--game", dir).Code);
        Assert.False(File.Exists(P("o.pmp")));
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-4")]
    [Trait("Plan", "EDGE-refit-variant-repoint-15")]
    public void Pack_Failure_LeavesOutAlone()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        File.WriteAllText(P("out.pmp"), "keep");
        var (code, _, err) = Run(P("in.pmp"), P("out.pmp"), game: _ => throw new IOException("no game"));
        Assert.Equal(1, code);
        Assert.Single(err.Trim().Split('\n'));
        Assert.Equal("keep", File.ReadAllText(P("out.pmp")));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
        // Replaced only on success.
        Assert.Equal(0, Run(P("in.pmp"), P("out.pmp")).Code);
        Assert.NotEqual("keep", File.ReadAllText(P("out.pmp")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-15")]
    public void Pack_OutFolderCreated()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        var output = Path.Combine(dir, "new", "deeper", "out.pmp");
        Assert.Equal(0, Run(P("in.pmp"), output).Code);
        Assert.True(File.Exists(output));
    }

    // ── AC-5: the report ────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-5")]
    public void Pack_ReportShape()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var mod = kit.Dress("Top", Top);
        kit.Mod("Several", TopModel((1, "a"), (2, "a")));   // a second pack, below
        Pack(mod, P("in.pmp"));
        var (code, o, _) = Run(P("in.pmp"), P("out.pmp"));
        Assert.Equal(0, code);
        Assert.StartsWith("{", o);
        Assert.Single(o.Trim().Split('\n'));
        var r = Report(o);
        Assert.Equal(["changed", "reconciled", "written", "left"], r.EnumerateObject().Select(p => p.Name));
        var w = Assert.Single(r.GetProperty("written").EnumerateArray());
        Assert.Equal(["item", "from", "folders", "variants", "copies"], w.EnumerateObject().Select(p => p.Name));
        Pack(Path.Combine(kit.ModsRoot, "Several"), P("several.pmp"));
        var l = Assert.Single(Report(Run(P("several.pmp"), P("several-out.pmp")).Out).GetProperty("left").EnumerateArray());
        Assert.Equal(["item", "reason"], l.EnumerateObject().Select(p => p.Name));
        foreach (var path in new[] { dir, kit.ModsRoot, Path.GetTempPath() })
            Assert.DoesNotContain(path.TrimEnd('\\').Replace("\\", "\\\\"), o, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-5")]
    public void Pack_NothingToFix_ByteCopy()
    {
        kit.Imc(Top, E(1), E(1), E(1));
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        var (code, o, _) = Run(P("in.pmp"), P("out.pmp"));
        Assert.Equal(0, code);
        var r = Report(o);
        Assert.False(r.GetProperty("changed").GetBoolean());
        Assert.False(r.GetProperty("reconciled").GetBoolean());
        Assert.Empty(r.GetProperty("written").EnumerateArray());
        Assert.Empty(r.GetProperty("left").EnumerateArray());
        Assert.Equal(File.ReadAllBytes(P("in.pmp")), File.ReadAllBytes(P("out.pmp")));
    }

    // ── AC-6: idempotent ────────────────────────────────────────────────────

    private void AssertSecondRunChangesNothing(string? firstDeclines, string? secondDeclines)
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        var first = Run(P("in.pmp"), P("once.pmp"), firstDeclines);
        Assert.True(first.Code == 0, first.Out + first.Err);
        var (code, o, e) = Run(P("once.pmp"), P("twice.pmp"), secondDeclines);
        Assert.True(code == 0, o + e);
        Assert.False(Report(o).GetProperty("changed").GetBoolean(), o);
        Assert.Equal(File.ReadAllBytes(P("once.pmp")), File.ReadAllBytes(P("twice.pmp")));
    }

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-6")]
    public void Pack_RunTwice_SecondChangesNothing() => AssertSecondRunChangesNothing(null, null);

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-6")]
    public void Pack_RunTwice_DeclinesThenNone() => AssertSecondRunChangesNothing(Top.Key, null);

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-6")]
    public void Pack_RunTwice_DeclinesBoth() => AssertSecondRunChangesNothing(Top.Key, Top.Key);

    // ── AC-10: usage ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-10")]
    public void Usage_ListsVariantRepoint()
    {
        Assert.Contains("--variant-repoint <pack.pmp> --game", RefitProgram.Usage);
        Assert.Contains("--out <fixed.pmp>", RefitProgram.Usage);
        Assert.Contains("--declines", RefitProgram.Usage);
    }

    // ── AC-11: declines ─────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-variant-repoint-11")]
    [Trait("Plan", "AC-refit-variant-repoint-3")]
    public void Pack_Declines_LeftAndRecorded()
    {
        StandardImc();
        var mod = kit.Dress("Top", Top);
        var before = FilesOf(mod, Default);
        var (_, report, installed) = Fix(mod, "top", Top.Key);
        Assert.True(report.GetProperty("changed").GetBoolean());
        Assert.Empty(report.GetProperty("written").EnumerateArray());
        var l = Assert.Single(report.GetProperty("left").EnumerateArray());
        Assert.Equal(Top.Label, l.GetProperty("item").GetString());
        Assert.Equal("declined", l.GetProperty("reason").GetString());
        Assert.Contains(Top.Key, VariantRepointWriter.ReadRecord(installed)!.Declined);
        Assert.Equal(before.OrderBy(k => k.Key), FilesOf(installed, Default).OrderBy(k => k.Key));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-26")]
    public void Pack_Declines_UnknownAndRepeatedKeys()
    {
        StandardImc();
        var (_, _, first) = Fix(kit.Dress("Top", Top), "top", Top.Key);
        var (_, report, second) = Fix(first, "again", $"{Top.Key};{Earring.Key};{Top.Key}");
        Assert.Equal("declined", Assert.Single(report.GetProperty("left").EnumerateArray()).GetProperty("reason").GetString());
        var declined = VariantRepointWriter.ReadRecord(second)!.Declined;
        Assert.Equal(1, declined.Count(k => string.Equals(k, Top.Key, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, declined.Count(k => string.Equals(k, Earring.Key, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(2, declined.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-30")]
    public void Pack_BadDeclineKey_Exit2()
    {
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        foreach (var bad in new[] { "x/../y", "Equipment/6255", "Weapon/1/Body", "Equipment/6255/Body\u001b[2J" })
        {
            var (code, _, err) = Dispatch("--variant-repoint", P("in.pmp"), "--game", dir, "--out", P("o.pmp"), "--declines", bad);
            Assert.Equal(2, code);
            Assert.DoesNotContain("\u001b", err, StringComparison.Ordinal);
        }
        Assert.False(File.Exists(P("o.pmp")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-30")]
    public void Pack_DeclinesWithUnreadableRecord_Exit1()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"), [("Proteus/variantrepoint.json", U("{bad"))]);
        var hash = Hash(P("in.pmp"));
        var (code, _, err) = Run(P("in.pmp"), P("out.pmp"), Top.Key);
        Assert.Equal(1, code);
        Assert.Contains("variantrepoint.json", err);
        Assert.False(File.Exists(P("out.pmp")));
        Assert.Equal(hash, Hash(P("in.pmp")));
    }

    // ── edges ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("manipulation")]
    [InlineData("group")]
    [Trait("Plan", "EDGE-refit-variant-repoint-2")]
    public void Pack_AuthorImcClaim_SkipsOnlyThatVariant(string how)
    {
        StandardImc();   // the author sends variant 2 to folder 3
        var mod = how == "manipulation"
            ? kit.Mod("Top", TopModel((1, "a")), defaultManips: [VariantRepointTestKit.Imc(Top, 2, E(3))])
            : kit.Mod("Top", TopModel((1, "a")),
                      rawGroups: [ImcGroup("Mat", Top, allVariants: false, variant: 2, onlyAttributes: false, material: 3)]);
        var (_, report, installed) = Fix(mod, "top");
        var w = Assert.Single(report.GetProperty("written").EnumerateArray());
        Assert.Equal([2], Ints(w.GetProperty("folders")));
        Assert.Equal([3], Ints(w.GetProperty("variants")));
        Assert.DoesNotContain(MaterialPath(Top, 3), FilesOf(installed, Default).Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-2")]
    public void Pack_OnlyAttributesGroup_NotAClaim()
    {
        StandardImc();
        var (_, report, _) = Fix(kit.Mod("Top", TopModel((1, "a")), rawGroups: [ImcGroup("Parts", Top)]), "top");
        Assert.Equal([2, 3], Ints(Assert.Single(report.GetProperty("written").EnumerateArray()).GetProperty("folders")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-3")]
    public void Pack_MaterialZeroAndOwnFolder_NoCopy()
    {
        kit.Imc(Top, E(1), E(0), E(1), E(2));
        var (_, report, installed) = Fix(kit.Dress("Top", Top), "top");
        var w = Assert.Single(report.GetProperty("written").EnumerateArray());
        Assert.Equal([2], Ints(w.GetProperty("folders")));
        Assert.Equal([3], Ints(w.GetProperty("variants")));
        Assert.DoesNotContain(FilesOf(installed, Default).Keys, k => k.Contains("/v0000/", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-refit-variant-repoint-4")]
    public void Pack_NoImc_Left(bool throwing)
    {
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        Func<string, Func<string, byte[]?>> game = throwing ? _ => _ => throw new IOException("sqpack read") : KitGame;
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"), game: game);
        Assert.True(code == 0, o + e);
        var r = Report(o);
        Assert.Equal("no-imc", Assert.Single(r.GetProperty("left").EnumerateArray()).GetProperty("reason").GetString());
        Assert.False(r.GetProperty("changed").GetBoolean());
    }

    [Theory]
    [InlineData("model")]
    [InlineData("material")]
    [Trait("Plan", "EDGE-refit-variant-repoint-5")]
    [Trait("Plan", "EDGE-refit-variant-repoint-14")]
    public void Pack_ModelOrMaterialOnly_Nothing(string only)
    {
        StandardImc();
        var files = only == "model" ? new Dictionary<string, string> { [ModelPath(Top)] = "top.mdl" }
                                    : new Dictionary<string, string> { [MaterialPath(Top, 1)] = "top_a.mtrl" };
        Pack(kit.Mod("Top", files), P("in.pmp"));
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 0, o + e);
        var r = Report(o);
        Assert.Empty(r.GetProperty("written").EnumerateArray());
        Assert.Empty(r.GetProperty("left").EnumerateArray());
        Assert.Equal(0, opens);
        Assert.Equal(File.ReadAllBytes(P("in.pmp")), File.ReadAllBytes(P("out.pmp")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-14")]
    public void Pack_GameFolderMissing_Exit1()
    {
        Pack(kit.Dress("Top", Top), P("in.pmp"));
        var (code, _, err) = Dispatch("--variant-repoint", P("in.pmp"), "--game", P("no-such-game"), "--out", P("out.pmp"));
        Assert.Equal(1, code);
        Assert.Contains("game", err);
        Assert.False(File.Exists(P("out.pmp")));
        // A pack with nothing to look up never opens the game: the same missing folder is fine.
        Pack(kit.Mod("ModelOnly", new() { [ModelPath(Top)] = "top.mdl" }), P("model.pmp"));
        Assert.Equal(0, Dispatch("--variant-repoint", P("model.pmp"), "--game", P("no-such-game"), "--out", P("model-out.pmp")).Code);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-6")]
    public void Pack_PerContainerCopies()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var mod = kit.Mod("Top", new() { [ModelPath(Top)] = "top.mdl" }, groups:
        [
            ("Colour", "Single", [("Red", new() { [MaterialPath(Top, 1, "a")] = "red.mtrl" }, []),
                                  ("Blue", new() { [MaterialPath(Top, 1, "a")] = "blue.mtrl" }, [])]),
            ("Mix", "Combining", [("X", new() { [MaterialPath(Top, 1, "b")] = "x0.mtrl" }, []),
                                  ("Y", new() { [MaterialPath(Top, 1, "b")] = "x1.mtrl" }, [])]),
        ]);
        var (_, _, installed) = Fix(mod, "top");
        Assert.Equal("red.mtrl", FilesOf(installed, new("Colour", "Red"))[MaterialPath(Top, 2, "a")]);
        Assert.Equal("blue.mtrl", FilesOf(installed, new("Colour", "Blue"))[MaterialPath(Top, 2, "a")]);
        Assert.Equal("x0.mtrl", FilesOf(installed, new("Mix", null, 0))[MaterialPath(Top, 2, "b")]);
        Assert.Equal("x1.mtrl", FilesOf(installed, new("Mix", null, 1))[MaterialPath(Top, 2, "b")]);
        Assert.DoesNotContain(MaterialPath(Top, 2, "a"), FilesOf(installed, Default).Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-7")]
    public void Pack_Accessories_ReadOwnSlot()
    {
        kit.ImcSlots("a0053", (SlotIndex(Earring), [E(1), E(2)]), (SlotIndex(RightRing), [E(1), E(3)]));
        var mod = kit.Mod("Acc", new()
        {
            [ModelPath(Earring)] = "ear.mdl", [MaterialPath(Earring, 1)] = "ear.mtrl",
            [ModelPath(RightRing)] = "rir.mdl", [MaterialPath(RightRing, 1)] = "rir.mtrl",
        });
        var (_, _, installed) = Fix(mod, "acc");
        var files = FilesOf(installed, Default);
        Assert.Contains(MaterialPath(Earring, 2), files.Keys);
        Assert.DoesNotContain(MaterialPath(Earring, 3), files.Keys);
        Assert.Contains(MaterialPath(RightRing, 3), files.Keys);
        Assert.DoesNotContain(MaterialPath(RightRing, 2), files.Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-8")]
    public void Pack_TwoItems_OneLeft()
    {
        StandardImc();   // no a0053 .imc: the earring has no IMC to read
        var files = TopModel((1, "a"));
        files[ModelPath(Earring)] = "ear.mdl";
        files[MaterialPath(Earring, 1)] = "ear.mtrl";
        var (_, report, _) = Fix(kit.Mod("Both", files), "both");
        Assert.Equal(Top.Label, Assert.Single(report.GetProperty("written").EnumerateArray()).GetProperty("item").GetString());
        var l = Assert.Single(report.GetProperty("left").EnumerateArray());
        Assert.Equal(Earring.Label, l.GetProperty("item").GetString());
        Assert.Equal("no-imc", l.GetProperty("reason").GetString());
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-9")]
    public void Pack_SeveralRaces_AllNamesCopied()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var files = TopModel((1, "a"));
        files[Top.MaterialDir(1) + "mt_c0101e6255_top_a.mtrl"] = "men.mtrl";
        var (_, _, installed) = Fix(kit.Mod("Top", files), "top");
        var got = FilesOf(installed, Default);
        Assert.Equal("top_a.mtrl", got[MaterialPath(Top, 2)]);
        Assert.Equal("men.mtrl", got[Top.MaterialDir(2) + "mt_c0101e6255_top_a.mtrl"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-10")]
    public void Pack_RecordPresent_OnlyMissingCopiesAdded()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var (_, _, first) = Fix(kit.Dress("Top", Top), "top");
        kit.Imc(Top, E(1), E(1), E(2), E(3));
        var (_, report, second) = Fix(first, "again");
        Assert.False(report.GetProperty("reconciled").GetBoolean());
        Assert.Equal([3], Ints(Assert.Single(report.GetProperty("written").EnumerateArray()).GetProperty("folders")));
        var entry = Assert.Single(VariantRepointWriter.ReadRecord(second)!.Items);
        Assert.Equal(new[] { MaterialPath(Top, 2), MaterialPath(Top, 3) }.Order(), entry.Redirects.Select(x => x.GamePath).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-refit-variant-repoint-11")]
    public void Pack_ProteusSidecarPack_Left(bool declines)
    {
        StandardImc();
        var mod = kit.Dress("Pack", Top);
        Directory.CreateDirectory(Path.Combine(mod, "Proteus"));
        File.WriteAllText(Path.Combine(mod, "Proteus", "metadata.json"), "{}");
        Pack(mod, P("in.pmp"));
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"), declines ? Top.Key : null);
        Assert.True(code == 0, o + e);
        Assert.Equal("proteus-pack", Assert.Single(Report(o).GetProperty("left").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Equal(File.ReadAllBytes(P("in.pmp")), File.ReadAllBytes(P("out.pmp")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-refit-variant-repoint-12")]
    public void Pack_V3_Left(bool declines)
    {
        StandardImc();
        Pack(kit.LegacyMod("Old", Top), P("in.pmp"), stubs: false);
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"), declines ? Top.Key : null);
        Assert.True(code == 0, o + e);
        Assert.Equal("legacy-mod", Assert.Single(Report(o).GetProperty("left").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Equal(File.ReadAllBytes(P("in.pmp")), File.ReadAllBytes(P("out.pmp")));
    }

    public static TheoryData<string> Malformed => new()
    {
        "not-a-zip", "no-meta", "traversal", "rooted", "drive", "two-meta", "two-records", "two-metadata",
        "manifest-over-cap", "manifest-inflates-past", "total-over-cap", "group-files-over-cap", "entries-over-cap",
        "directory",
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    [Trait("Plan", "EDGE-refit-variant-repoint-13")]
    public void Pack_Malformed_Exit1(string kind)
    {
        StandardImc();
        var meta = File.ReadAllBytes(Path.Combine(kit.Dress("Top", Top), "meta.json"));
        string pack = P("bad.pmp");
        PackReadLimits? limits = null;
        switch (kind)
        {
            case "not-a-zip": File.WriteAllText(pack, "hello"); break;
            case "no-meta": Zip(pack, ("default_mod.json", U("{}"))); break;
            case "traversal": Zip(pack, ("meta.json", meta), ("../evil.json", U("{}"))); break;
            case "rooted": Zip(pack, ("meta.json", meta), ("/evil.json", U("{}"))); break;
            case "drive": Zip(pack, ("meta.json", meta), ("C:/evil.json", U("{}"))); break;
            case "two-meta": Zip(pack, ("meta.json", meta), ("meta.json", meta)); break;
            case "two-records":
                Zip(pack, ("meta.json", meta), ("Proteus/variantrepoint.json", U("{}")), ("proteus/VariantRepoint.json", U("{}")));
                break;
            case "two-metadata":
                Zip(pack, ("meta.json", meta), ("Proteus/metadata.json", U("{}")), ("Proteus\\metadata.json", U("{}")));
                break;
            case "manifest-over-cap":
                Zip(pack, ("meta.json", meta));
                limits = new PackReadLimits { MaxManifestBytes = meta.Length - 1 };
                break;
            case "manifest-inflates-past":
                Zip(pack, ("meta.json", U(new string(' ', 5000) + "{}")));
                PatchDeclaredSize(pack, "meta.json", 100);
                limits = new PackReadLimits { MaxManifestBytes = 1000 };
                break;
            case "total-over-cap":
                Zip(pack, ("meta.json", meta), ("group_001_a.json", meta));
                limits = new PackReadLimits { MaxManifestTotalBytes = meta.Length + 10 };
                break;
            case "group-files-over-cap":
                Zip(pack, ("meta.json", meta), ("group_001_a.json", U("{}")), ("group_002_b.json", U("{}")));
                limits = new PackReadLimits { MaxGroupFiles = 1 };
                break;
            case "entries-over-cap":
                Zip(pack, ("meta.json", meta), ("a.mtrl", U("a")), ("b.mtrl", U("b")));
                limits = new PackReadLimits { MaxEntries = 2 };
                break;
            case "directory": pack = kit.ModsRoot; break;
        }
        var (code, o, err) = Run(pack, P("out.pmp"), limits: limits);
        Assert.True(code == 1, kind + ": " + o + err);
        Assert.Single(err.Trim().Split('\n'));
        Assert.Empty(o);
        Assert.False(File.Exists(P("out.pmp")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-16")]
    public void Pack_UnreadableRecord_Exit1()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"), [("Proteus/variantrepoint.json", U("{bad"))]);
        var (code, _, err) = Run(P("in.pmp"), P("out.pmp"));
        Assert.Equal(1, code);
        Assert.Contains("write-failed", err);
        Assert.False(File.Exists(P("out.pmp")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-17")]
    public void Pack_HostileNames_NotEchoed()
    {
        StandardImc();
        var mod = kit.Mod("Top", new() { [ModelPath(Top)] = "top.mdl" }, groups:
        [
            ("Colour\u001b[31m\u202e", "Single", [("Red\u0007", new() { [MaterialPath(Top, 1)] = "red.mtrl" }, [])]),
        ]);
        var m = Manifest(mod);
        m["Name"] = "Evil\u001b]0;pwned\u0007";
        WriteManifest(mod, m);
        Pack(mod, P("in.pmp"));
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 0, o + e);
        foreach (var bad in new[] { "\u001b", "\u202e", "\u0007", "Evil", "Colour", "Red" })
            Assert.DoesNotContain(bad, o, StringComparison.Ordinal);
        var (code2, _, err) = Dispatch("--variant-repoint", P("in.pmp"), "--game", dir, "--out", P("o2.pmp"), "--x\u001b[2J", "y");
        Assert.Equal(2, code2);
        Assert.DoesNotContain("\u001b", err, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-18")]
    public void Pack_UnchangedEntriesCarriedOver()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"), [("Proteus/parts.json", U("{\"keep\":1}")), ("files/z.tex", new byte[3000])]);
        Assert.Equal(0, Run(P("in.pmp"), P("out.pmp")).Code);
        var input = ReadPackEntries(P("in.pmp"));
        var output = ReadPackEntries(P("out.pmp"));
        Assert.Equal(input.Select(x => x.Name).Append("Proteus/variantrepoint.json"), output.Select(x => x.Name));
        foreach (var (name, bytes) in input.Where(x => x.Name != "meta.json"))
            Assert.Equal(bytes, output.First(x => x.Name == name).Bytes);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-18")]
    public void Pack_CarriedEntryInflatesPastDeclared_Exit1()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"), [("files/big.bin", U(new string('x', 5000)))]);
        PatchDeclaredSize(P("in.pmp"), "files/big.bin", 100);
        var (code, _, err) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 1, err);
        Assert.False(File.Exists(P("out.pmp")));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-31")]
    public void Pack_RebuildOverTotalCap_Exit1()
    {
        StandardImc();
        Pack(kit.Dress("Top", Top), P("in.pmp"), [("files/z.tex", new byte[2048])]);
        var (code, _, err) = Run(P("in.pmp"), P("out.pmp"), limits: new PackReadLimits { MaxCarriedBytes = 1024 });
        Assert.True(code == 1, err);
        Assert.False(File.Exists(P("out.pmp")));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-24")]
    public void Pack_ReconcileOnly_CopyRemovedByHand_Declined()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var (_, _, first) = Fix(kit.Dress("Top", Top), "top");
        EditFiles(first, f => f.Remove(MaterialPath(Top, 2)));
        var (_, report, second) = Fix(first, "again");
        Assert.True(report.GetProperty("reconciled").GetBoolean());
        Assert.True(report.GetProperty("changed").GetBoolean());
        Assert.Empty(report.GetProperty("written").EnumerateArray());
        Assert.Contains(Top.Key, VariantRepointWriter.ReadRecord(second)!.Declined);
        Assert.DoesNotContain(MaterialPath(Top, 2), FilesOf(second, Default).Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-24")]
    public void Pack_ReconcileOnly_FolderMoved_RecordLeftOut()
    {
        kit.Imc(Top, E(1), E(1), E(2));
        var (_, _, first) = Fix(kit.Dress("Top", Top), "top");
        // The author now ships folder 4: our copies point at a folder the mod no longer dresses.
        EditFiles(first, f =>
        {
            var file = f[MaterialPath(Top, 1)]!.GetValue<string>();
            f.Remove(MaterialPath(Top, 1));
            f[MaterialPath(Top, 4)] = file;
        });
        File.WriteAllText(Path.Combine(first, "Proteus", "parts.json"), "{}");
        kit.Imc(Top, E(4), E(4));
        Pack(first, P("moved.pmp"));
        var (code, o, e) = Run(P("moved.pmp"), P("moved-out.pmp"));
        Assert.True(code == 0, o + e);
        var r = Report(o);
        Assert.True(r.GetProperty("reconciled").GetBoolean());
        Assert.True(r.GetProperty("changed").GetBoolean());
        Assert.Empty(r.GetProperty("written").EnumerateArray());
        var names = ReadPackEntries(P("moved-out.pmp")).Select(x => x.Name).ToList();
        Assert.DoesNotContain(names, n => n.Equals("Proteus/variantrepoint.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(names, n => n.Equals("Proteus/parts.json", StringComparison.OrdinalIgnoreCase));
        var installed = kit.Unpack(P("moved-out.pmp"), "moved-installed");
        Assert.DoesNotContain(MaterialPath(Top, 2), FilesOf(installed, Default).Keys);
    }

    [Theory]
    [InlineData("options")]
    [InlineData("groups")]
    [Trait("Plan", "EDGE-refit-variant-repoint-25")]
    public void Pack_DuplicateNames_Left(string which)
    {
        kit.Imc(Top, E(1), E(1), E(2));
        kit.ImcSlots("a0053", (SlotIndex(Earring), [E(1), E(2)]));
        var defaults = new Dictionary<string, string>
        {
            [ModelPath(Top)] = "top.mdl", [ModelPath(Earring)] = "ear.mdl", [MaterialPath(Earring, 1)] = "ear.mtrl",
        };
        var groups = which == "options"
            ? new List<(string, string, (string, Dictionary<string, string>, object[])[])>
              {
                  ("Colour", "Single", [("Red", new() { [MaterialPath(Top, 1)] = "red.mtrl" }, []),
                                        ("red", new() { [MaterialPath(Top, 1)] = "red2.mtrl" }, [])]),
              }
            : [
                  ("Colour", "Single", [("Red", new() { [MaterialPath(Top, 1)] = "red.mtrl" }, [])]),
                  ("colour", "Single", [("Blue", new() { [MaterialPath(Top, 1)] = "blue.mtrl" }, [])]),
              ];
        var (_, report, installed) = Fix(kit.Mod("Dup", defaults, groups: groups), "dup");
        var l = Assert.Single(report.GetProperty("left").EnumerateArray());
        Assert.Equal(Top.Label, l.GetProperty("item").GetString());
        Assert.Equal("duplicate-options", l.GetProperty("reason").GetString());
        Assert.Equal(Earring.Label, Assert.Single(report.GetProperty("written").EnumerateArray()).GetProperty("item").GetString());
        Assert.DoesNotContain(PenumbraModMeta.ReadContainerRedirects(installed),
                              x => PenumbraModMeta.SameFile(x.GamePath, MaterialPath(Top, 2)));
    }
    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-17")]
    public void Pack_UnexpectedThrow_OneSanitizedLine()
    {
        // Two source keys differing only by case (a control character in the name): the writer's copy map throws.
        kit.Imc(Top, E(1), E(1), E(2));
        var name = Top.MaterialDir(1) + "mt_c0201e6255_top_\u001b[2Jx.mtrl";
        var mod = kit.Mod("Top", new() { [ModelPath(Top)] = "top.mdl", [name] = "a.mtrl", [name.ToUpperInvariant()] = "b.mtrl" });
        Pack(mod, P("in.pmp"));
        var (code, o, err) = Run(P("in.pmp"), P("out.pmp"));
        Assert.Equal(1, code);
        Assert.Empty(o);
        Assert.Single(err.Trim().Split('\n'));
        Assert.DoesNotContain("\u001b", err, StringComparison.Ordinal);
        Assert.DoesNotContain("mt_c0201", err, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(P("out.pmp")));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-18")]
    public void Pack_RebuildKeepsMarkersDuplicatesAndSpelling()
    {
        StandardImc();
        var meta = File.ReadAllBytes(Path.Combine(kit.Dress("Top", Top), "meta.json"));
        var record = U("{\"Version\":2,\"Fingerprint\":\"\",\"Items\":[],\"Declined\":[\"Accessory/53/Ears\"]}");
        Zip(P("in.pmp"), ("meta.json", meta), ("files/", Array.Empty<byte>()), ("files/dup.tex", U("first")), ("top.mdl", U("m")),
            ("files/dup.tex", U("second")), (@"chara\x.tex", U("x")), ("top_a.mtrl", U("t")),
            ("proteus/VariantRepoint.json", record));
        var (code, o, e) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 0, o + e);
        Assert.True(Report(o).GetProperty("changed").GetBoolean());
        var input = ReadPackEntries(P("in.pmp"));
        var output = ReadPackEntries(P("out.pmp"));
        Assert.Equal(input.Select(x => x.Name), output.Select(x => x.Name));   // nothing appended: the record replaced in place
        Assert.Equal(["first", "second"], output.Where(x => x.Name == "files/dup.tex").Select(x => Encoding.UTF8.GetString(x.Bytes)));
        Assert.Equal(U("x"), output.Single(x => x.Name == @"chara\x.tex").Bytes);
        var rec = JsonDocument.Parse(output.Single(x => x.Name == "proteus/VariantRepoint.json").Bytes).RootElement;
        Assert.Contains("Accessory/53/Ears", rec.GetProperty("Declined").EnumerateArray().Select(x => x.GetString()));
        Assert.NotEmpty(rec.GetProperty("Items").EnumerateArray());
    }

    [Theory]
    [Trait("Plan", "EDGE-refit-variant-repoint-13")]
    [InlineData("{ not json")]
    [InlineData("[1,2,3]")]
    [InlineData("")]
    public void Pack_UnreadableMeta_Exit1(string meta)
    {
        Zip(P("in.pmp"), ("meta.json", U(meta)), ("top.mdl", U("m")));
        var (code, o, err) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 1, o + err);
        Assert.Contains("not-a-pack", err, StringComparison.Ordinal);
        Assert.False(File.Exists(P("out.pmp")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-13")]
    public void Pack_MetaWithBomCommentsAndTrailingComma_Read()
    {
        Zip(P("in.pmp"), ("meta.json", [0xEF, 0xBB, 0xBF, .. U("{ // a comment\n \"FileVersion\": 3, \"Name\": \"x\", }")]));
        var (code, o, err) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 0, o + err);
        Assert.False(Report(o).GetProperty("changed").GetBoolean());
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-variant-repoint-13")]
    public void Pack_UnsafeDirectoryMarker_NotCarriedIntoARebuild()
    {
        StandardImc();
        var meta = File.ReadAllBytes(Path.Combine(kit.Dress("Top", Top), "meta.json"));
        Zip(P("in.pmp"), ("meta.json", meta), ("../../x/", Array.Empty<byte>()), ("top.mdl", U("m")), ("top_a.mtrl", U("t")));
        var (code, _, err) = Run(P("in.pmp"), P("out.pmp"));
        Assert.True(code == 1, err);
        Assert.False(File.Exists(P("out.pmp")));
    }
}
