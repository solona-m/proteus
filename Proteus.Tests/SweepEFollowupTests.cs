using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.IssueSweepEWiringTests;

namespace Proteus.Tests;

/// <summary>#248: a setting changed while a composite runs costs it none of its sources. #249: a refit saved again over a
/// brushed model retires the brush's record, from the Body size tool and auto refit too. The wiring is checked as text where
/// the compositor or a panel can't be built.</summary>
public sealed class SweepEFollowupTests : IDisposable
{
    private const string Skin = "chara/human/c0201/obj/body/b0001/texture/skin_d.tex";
    private const string ModFile = @"C:\mods\Body\skin_d.tex";
    private const string Events = "Services/CompositorService.Events.cs";
    private const string Upstream = "Services/CompositorService.Upstream.cs";

    private readonly string temp = Path.Combine(Path.GetTempPath(), "proteus-followup-" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(temp, "Outfit");

    public SweepEFollowupTests()
    {
        Directory.CreateDirectory(Mod);
        File.WriteAllText(Path.Combine(Mod, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Test Outfit", "Someone", ""));
    }

    public void Dispose()
    {
        try { Directory.Delete(temp, true); } catch (IOException) { }
    }

    private static ConcurrentDictionary<string, string> Sources(params (string Path, string File)[] of)
        => new(of.ToDictionary(o => o.Path, o => o.File), StringComparer.OrdinalIgnoreCase);

    private static ConcurrentDictionary<string, byte> Marks(params string[] of)
        => new(of.ToDictionary(o => o, _ => (byte)0), StringComparer.OrdinalIgnoreCase);

    // ── #248: the sources ───────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-1")]
    public void Invalidate_ChangesNoSource()
    {
        // [AC-sweep-e-followup-1]
        string invalidate = Member(Source(Events), "private void InvalidateUpstreamCache(");
        foreach (string no in new[] { ".Clear()", "TryRemove", "TriggerRecomposite" }) Assert.DoesNotContain(no, invalidate);
        // Renewed by the prime alone.
        int calls = Directory.GetFiles(Path.GetDirectoryName(PathOf(Events))!, "CompositorService*.cs")
                             .Sum(f => Regex.Matches(File.ReadAllText(f), @"(?<!void )\bRenewUpstreams\(").Count);
        Assert.Equal(1, calls);
        Assert.Contains("RenewUpstreams(now.Files.ContainsKey)", Member(Source(Upstream), "private List<string> PrimeUpstreamCache("));
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-1")]
    public void KeptSource_AnswersAMaskedPath()
    {
        // [AC-sweep-e-followup-1] Kept, and asked for again.
        var sources = Sources((Skin, ModFile));
        var unsettled = Marks();
        CompositorService.RenewSources(sources, unsettled, _ => true);
        Assert.True(unsettled.ContainsKey(Skin));
        Assert.Equal((ModFile, false), CompositorService.MaskedAnswer(Skin, sources[Skin], _ => true));
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-6")]
    public void Renew_DropsUnmaskedPaths()
    {
        // [EDGE-sweep-e-followup-6] Penumbra answers those live; every masked path stays, primed as a base or not.
        const string host = "chara/accessory/a0053/model/c0201a0053_rir.mdl", worn = "chara/equipment/e0001/model/c0201e0001_top.mdl";
        var sources = Sources((Skin, ModFile), (host, @"C:\mods\Ring\r.mdl"), (worn, @"C:\mods\Top\t.mdl"));
        var unsettled = Marks(worn);
        CompositorService.RenewSources(sources, unsettled, p => p != worn);
        Assert.Equal(new[] { host, Skin }.Order(), sources.Keys.Order());
        Assert.Equal(new[] { host, Skin }.Order(), unsettled.Keys.Order());
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-4")]
    public void WithdrawnPath_IsAskedLive()
    {
        // [AC-sweep-e-followup-4] Kept after a miss, then taken out of our manifest: the old file must not be read on.
        const string withdrawn = "a.tex", masked = "b.tex", previewed = "c.tex", settled = "d.tex";
        var sources = Sources((withdrawn, ModFile), (masked, ModFile), (previewed, ModFile), (settled, ModFile));
        var unsettled = Marks(withdrawn, masked, previewed);
        CompositorService.ForgetWithdrawn(sources, unsettled, p => p == masked, p => p == previewed);
        Assert.Equal([masked, previewed, settled], sources.Keys.Order());
        Assert.Equal([masked, previewed], unsettled.Keys.Order());
        string prime = Member(Source(Upstream), "private List<string> PrimeUpstreamCache(");
        int forget = At(prime, "ForgetWithdrawn(_upstreamByGamePath, _upstreamUnsettled, now.Files.ContainsKey, ShowsPreview);");
        Assert.True(At(prime, "RenewUpstreams(now.Files.ContainsKey)") < forget && forget < At(prime, "var needPrime ="));
        // Out of date sources are not shown as current.
        Assert.Contains("BaseUpstreams()\n        => Volatile.Read(ref _upstreamsStale) != 0 ? []", Source(Upstream));
    }

    [Theory]
    [Trait("Plan", "AC-sweep-e-followup-4")]
    [Trait("Plan", "EDGE-sweep-e-followup-4")]
    [Trait("Plan", "EDGE-sweep-e-followup-5")]
    [InlineData(ModFile, false, true, ModFile)]   // no answer: kept
    [InlineData(ModFile, false, false, null)]     // no answer, and its file is gone
    [InlineData(ModFile, true, true, null)]       // the mod was switched off, its file still on disk
    [InlineData(Skin, true, false, Skin)]         // vanilla stays vanilla
    [InlineData(Skin, false, false, Skin)]
    [InlineData(null, false, true, null)]
    [InlineData(null, true, true, null)]
    public void PrimeTimedOut_KeepsTheSource(string? was, bool gameData, bool exists, string? kept)
        // [AC-sweep-e-followup-4] [EDGE-sweep-e-followup-4] [EDGE-sweep-e-followup-5]
        => Assert.Equal(kept, CompositorService.KeptAfterMiss(Skin, was, gameData, _ => exists));

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-4")]
    public void PrimeTimedOut_IsWiredIn()
    {
        // [AC-sweep-e-followup-4]
        string prime = Member(Source(Upstream), "private List<string> PrimeUpstreamCache(");
        int kept = At(prime, "KeptAfterMiss(p, before, gameData, File.Exists)");
        Assert.True(kept < prime.IndexOf("_upstreamUnsettled[p] = 0;", kept, StringComparison.Ordinal));
        // Vanilla before and no answer now: not taken for unknown.
        Assert.True(At(prime, "var wasGameData = _upstreamIsGameData.Keys") < At(prime, "RenewUpstreams("));
        Assert.Contains("wasGameData.Contains(p)) _upstreamIsGameData[p] = 0;", prime);
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-4")]
    public void GamePathEcho_NeverReplacesAKeptFile()
    {
        // [AC-sweep-e-followup-4] Echoed while Penumbra is rebuilding; a real answer, or a file that is gone, does replace it.
        Assert.True(CompositorService.KeepsOverEcho(Skin, Skin.ToUpperInvariant(), ModFile, _ => true));
        Assert.False(CompositorService.KeepsOverEcho(Skin, Skin, ModFile, _ => false));
        Assert.False(CompositorService.KeepsOverEcho(Skin, @"C:\mods\Other\skin_d.tex", ModFile, _ => true));
        Assert.False(CompositorService.KeepsOverEcho(Skin, Skin, Skin, _ => true));
        string up = Source(Upstream);
        int asked = At(up, "&& KeepsOverEcho(gamePath, disk, kept, File.Exists))");
        Assert.True(asked < up.IndexOf("_upstreamByGamePath[gamePath] = disk;", asked, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-3")]
    public void VanillaTexture_KeepsItsFingerprintLine()
    {
        // [AC-sweep-e-followup-3] Settled as vanilla, renewed, answered game data once: the same line, so no composite.
        var sources = Sources((Skin, Skin));
        string before = CompositorService.FingerprintBaseLine(Skin, sources[Skin], null, false);
        CompositorService.RenewSources(sources, Marks(), _ => true);
        string? kept = CompositorService.KeptAfterMiss(Skin, sources[Skin], gameData: true, _ => false);
        Assert.Equal(before, CompositorService.FingerprintBaseLine(Skin, kept, null, false));
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-1")]
    [Trait("Plan", "EDGE-sweep-e-followup-2")]
    [Trait("Plan", "EDGE-sweep-e-followup-3")]
    public void StaleRun_RenewsNothing_FlagTakenOnce()
    {
        // [EDGE-sweep-e-followup-1] [EDGE-sweep-e-followup-2] [EDGE-sweep-e-followup-3]
        string prime = Member(Source(Upstream), "private List<string> PrimeUpstreamCache(");
        int locked = At(prime, "lock (_manifestLock)"), current = At(prime, "if (!current()) return baseKeys;"),
            readable = At(prime, "if (live is { } now)"), taken = At(prime, "Interlocked.Exchange(ref _upstreamsStale, 0) != 0) RenewUpstreams("),
            need = At(prime, "var needPrime =");
        Assert.True(locked < current && current < readable && readable < taken && taken < need);
        string bases = Member(Source("Services/CompositorService.CompositeRun.cs"), "private bool PrimeBases(");
        Assert.Contains("!ct.IsCancellationRequested && !compositor.Superseded(epoch)", bases);
        Assert.Contains("if (!Current()) return false;", bases);
    }

    // ── #248: whether anything moved ────────────────────────────────────────

    [Theory]
    [Trait("Plan", "EDGE-sweep-e-followup-7")]
    [InlineData(false, 1199, 1199, false)]
    [InlineData(false, 1200, 1200, true)]
    [InlineData(true, 1200, 1200, false)]
    [InlineData(true, 9_999, 9_999, false)]
    [InlineData(true, 10_000, 10_000, true)]
    [InlineData(true, 100, 10_000, false)]     // a change that joined at 9.9 s still gets its own wait
    [InlineData(false, 100, 10_000, false)]
    public void RecheckDue_Table(bool busy, long sinceChange, long waited, bool due)
        // [EDGE-sweep-e-followup-7]
        => Assert.Equal(due, CompositorService.RecheckDue(busy, sinceChange, waited));

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-8")]
    public void Touch_RestartsTheWait()
    {
        // [EDGE-sweep-e-followup-8]
        var recheck = new RecheckDebt(1000);
        static Func<long, bool> At(long now) => changed => CompositorService.RecheckDue(false, now - changed, now);
        Assert.True(recheck.Touch(2000));
        Assert.False(recheck.TrySeal(At(2200)));
        Assert.True(recheck.TryMerge(3000, false, true));
        Assert.False(recheck.TrySeal(At(3200)));
        Assert.True(recheck.TrySeal(At(4200)));
        // Judging now: a change from here on, owing or not, schedules its own. What was owed is still there to judge.
        Assert.False(recheck.Touch(4300));
        Assert.False(recheck.TryMerge(4300, false, false));
        Assert.Equal(new RecheckDebt.Debt(3000, false, true), recheck.Take());
        Assert.Null(recheck.Close());
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-8")]
    public void SealedRecheck_MakesWayAtOnce()
    {
        // [EDGE-sweep-e-followup-8] Else the refused change would spin until the verdict is done.
        string schedule = Member(Source(Events), "private void ScheduleMovedBaseRecheck(");
        int sealedAt = At(schedule, "mine.TrySeal("), verdict = At(schedule, "ModSettingMovedABase(supplied");
        int evaluating = At(schedule, "NoteEvaluating(modDir, +1);"), away = At(schedule, "_pendingMoveRecheck.TryRemove(");
        Assert.True(sealedAt < evaluating && evaluating < away && away < verdict);
        Assert.Contains("if (judging) NoteEvaluating(modDir, -1);", schedule);
        Assert.Contains("pending.Touch(changedAt)", schedule);
    }

    [Theory]
    [Trait("Plan", "EDGE-sweep-e-followup-9")]
    [Trait("Plan", "AC-sweep-e-followup-3")]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]   // a deliberate change to a mod we don't read is still nothing
    public void Composing_SchedulesARecheck(bool composing, bool checkBasesMoved, bool recheck)
    {
        // [EDGE-sweep-e-followup-9] [AC-sweep-e-followup-3] Looked at again, and nothing else.
        var d = CompositorService.DecideSettingChange(surface: false, affects: false, checkBasesMoved, baseMoved: false,
                                                      shapesMoved: false, force: false, composing);
        Assert.Equal(new CompositorService.SettingDecision(CompositorService.SettingVerdict.Ignore, false, false, recheck), d);
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-9")]
    public void Composing_IsReadBeforeTheModIsClassified()
    {
        // [EDGE-sweep-e-followup-9]
        string src = Source(Events), eval = Member(src, "private void EvaluateSurfaceModOffThread(");
        Assert.True(At(eval, "bool composing = CompositeBusy;") < At(eval, "ClassifySurfaceMod(modDir)"));
        // What the mod provides is asked after the wait, when the composite that was running is on record.
        string schedule = Member(src, "private void ScheduleMovedBaseRecheck(");
        Assert.True(At(schedule, "mine.TrySeal(") < At(schedule, "supplied ??= ClassifySurfaceMod(modDir).Affects"));
        Assert.Contains("int cap = supplied == null ? UnknownModIdleCapMs : MovedBaseIdleCapMs;", schedule);
        Assert.False(CompositorService.RecheckDue(true, 30_000, 30_000, 60_000));
        Assert.True(CompositorService.RecheckDue(true, 60_000, 60_000, 60_000));
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-3")]
    public void StillNoBase_NoComposite_EvenBeforeTheFirstOne()
    {
        // [AC-sweep-e-followup-3] With no composite on record MovedABase answers "moved" to anything, so it is not asked.
        Assert.True(CompositorService.MovedABase([], null, null, _ => null, _ => false, _ => false, p => p, out _, out _));
        string schedule = Member(Source(Events), "private void ScheduleMovedBaseRecheck(");
        Assert.True(At(schedule, "bool moved = supplied.Count > 0 && ModSettingMovedABase(") < At(schedule, "TriggerRecomposite("));
        Assert.Contains("MaterialsOwedAtRecheck(moved, held,", schedule);   // the reload it owes is still judged
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-2")]
    public void MovedDuringARun_IsSeenAfterIt()
    {
        // [AC-sweep-e-followup-2] A → B → A: the run read B, so only its own record says the base moved.
        const string a = @"C:\mods\A\skin_d.tex", b = @"C:\mods\B\skin_d.tex";
        bool Moved(string read) => CompositorService.MovedABase([Skin], new Dictionary<string, string> { [Skin] = read },
            new HashSet<string> { Skin }, _ => a, _ => false, _ => false, p => p, out _, out _);
        Assert.False(Moved(a));
        Assert.True(Moved(b));
        Assert.False(CompositorService.RecheckDue(true, 5000, 5000));
        Assert.True(CompositorService.RecheckDue(false, 5000, 5000));
        // The worn garment's file is recorded as it is before the shell is cut from it, not after publishing.
        string run = Source("Services/CompositorService.CompositeRun.cs");
        Assert.Single(Regex.Matches(run, @"RecordShellSourceUpstreams\(\)"));
        Assert.True(At(run, "if (!compositor.Superseded(epoch)) compositor.RecordShellSourceUpstreams();") < At(run, "if (!BuildShells()) return;"));
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-10")]
    public void DeletedSource_NeedsAComposite()
    {
        // [EDGE-sweep-e-followup-10]
        var read = new Dictionary<string, string> { [Skin] = ModFile };
        Assert.True(CompositorService.MoveNeedsComposite(null, read, @"C:\mods", "Body"));
        Assert.False(CompositorService.MoveNeedsComposite(null, read, @"C:\mods", "Hat"));
        string src = Source(Events);
        Assert.Contains("if (!wasDiscovered && !wasComposed && !SuppliesASource(modDir))", Member(src, "private void OnModDeleted("));
        // The composite running now counts as well as the last one.
        int at = At(src, "private bool SuppliesASource(");
        string supplies = src[at..src.IndexOf(';', at)];
        Assert.Contains("_lastBaseUpstreams", supplies);
        Assert.Contains("_upstreamByGamePath", supplies);
    }

    // ── #249: files ─────────────────────────────────────────────────────────

    private const string GamePath = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Group = "Body — c0201e6255_top";

    private BodyRetargetWriter.Outcome Save(byte model, bool auto = false)
        => BodyRetargetWriter.Save(Mod, Group, GamePath, "Rue", "M", [new BodyRetargetWriter.Refit("Rue M", [model], "M")],
                                   auto: auto, retireBrushTo: SizeSetLaunch.RetiredBrushFolder(temp, Mod));

    private string RetiredHere => SizeSetLaunch.RetiredBrushFolder(temp, Mod);

    private string Rel => PenumbraModMeta.TryReadFileOptions(Mod, Group)!.Single(o => o.Name == "Rue M").Files[GamePath];

    private byte[] Model => File.ReadAllBytes(Path.Combine(Mod, Rel));

    private string Backup(string subdir = MeshVolumeService.BackupSubdir)
    {
        Assert.True(ModPath.TryBackup(Mod, subdir, Rel, out var backup));
        return backup;
    }

    private void Brush()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Backup())!);
        File.Copy(Path.Combine(Mod, Rel), Backup());
        File.WriteAllBytes(Path.Combine(Mod, Rel), [99]);
        File.WriteAllText(Path.Combine(Mod, "Proteus", MeshVolumeService.RecordFile), JsonSerializer.Serialize(new
        {
            Files = new[] { Rel },
            Versions = new Dictionary<string, int> { [Rel] = MeshVolumeSolve.Version },
            Worst = new Dictionary<string, float> { [Rel] = 0.001f },
        }));
    }

    [Theory]
    [Trait("Plan", "AC-sweep-e-followup-5")]
    [Trait("Plan", "AC-sweep-e-followup-6")]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedAgain_UndoKeepsTheNewSize(bool auto)
    {
        // [AC-sweep-e-followup-5] [AC-sweep-e-followup-6]
        Assert.True(Save(1, auto).Ok);
        Brush();
        var again = Save(2, auto);
        Assert.True(again.Ok, again.Message);
        Assert.Null(again.Warning);
        Assert.False(MeshVolumeService.IsPatched(Mod, Rel));
        Assert.Equal([1], File.ReadAllBytes(Assert.Single(Directory.GetFiles(RetiredHere, "*", SearchOption.AllDirectories))));
        MeshVolumeService.Revert(Mod);
        Assert.Equal([2], Model);
    }

    [Theory]
    [Trait("Plan", "AC-sweep-e-followup-7")]
    [InlineData(true)]
    [InlineData(false)]
    public void Refused_NothingWritten(bool blocked)
    {
        // [AC-sweep-e-followup-7] Backed up by hat fitting too, or the brush's record can't be read.
        Assert.True(Save(1).Ok);
        Brush();
        if (blocked)
        {
            string other = Backup(HatCompatService.BackupSubdir);
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            File.WriteAllBytes(other, [1]);
        }
        else File.WriteAllText(Path.Combine(Mod, "Proteus", MeshVolumeService.RecordFile), "{ not json");
        var refused = Save(2);
        Assert.False(refused.Ok);
        Assert.NotEmpty(refused.Message);
        Assert.Equal([99], Model);
        Assert.True(File.Exists(Backup()));
        Assert.False(Directory.Exists(RetiredHere));
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-12")]
    public void BackupLocked_WarningIsShown()
    {
        // [EDGE-sweep-e-followup-12]
        Assert.True(Save(1).Ok);
        Brush();
        using (new FileStream(Backup(), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var again = Save(2);
            Assert.True(again.Ok);
            Assert.NotNull(again.Warning);
        }
        Assert.Contains("outcome.Warning is { } warning ? outcome.Message + \"\\n\" + warning",
                        Member(Source("Gui/BodyRetargetPanel.cs"), "private void ConsumeSave("));
        // Auto refit: in chat before the size is switched on, which can fail, and in the line that stays.
        string wear = Member(Source("Services/AutoRefit/AutoRefitWatcher.cs"), "private async Task<(string Root, string Option, string? Warning)?> SaveAndWear(");
        Assert.True(At(wear, "Chat(\"[Proteus] \" + warning, problem: true)") < At(wear, "await Apply("));
        foreach (string file in new[] { "AutoRefitWatcher.cs", "AutoRefitWatcher.Accessories.cs", "AutoRefitWatcher.KeepEnds.cs" })
        {
            string src = Source("Services/AutoRefit/" + file);
            int warned = At(src, "if (saved.Warning != null) done += \" \" + saved.Warning;");
            Assert.StartsWith("Say(done);", src[(src.IndexOf('\n', warned) + 1)..].TrimStart());
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-15")]
    public void NeverBrushed_SavesAsBefore()
    {
        // [EDGE-sweep-e-followup-15]
        Assert.True(Save(1).Ok);
        var again = Save(2);
        Assert.True(again.Ok);
        Assert.Null(again.Warning);
        Assert.Equal([2], Model);
        Assert.False(Directory.Exists(RetiredHere));
    }

    // ── #249: wiring ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-5")]
    [Trait("Plan", "AC-sweep-e-followup-6")]
    public void EveryPluginSave_SaysWhereBrushBackupsGo()
    {
        // [AC-sweep-e-followup-5] [AC-sweep-e-followup-6]
        string root = Path.GetDirectoryName(PathOf("Plugin.cs"))!;
        int saves = 0;
        foreach (string dir in new[] { "Gui", "Services", "TestHarness", "Interop" })
            foreach (string file in Directory.GetFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
                foreach (Match call in Regex.Matches(File.ReadAllText(file), @"^(?!\s*//).*?\bBodyRetargetWriter\.Save\([^;]*;", RegexOptions.Multiline))
                {
                    saves++;
                    Assert.True(call.Value.Contains("retireBrushTo:"), $"{Path.GetFileName(file)}: {call.Value}");
                }
        Assert.Equal(3, saves);
    }

    [Fact]
    [Trait("Plan", "AC-sweep-e-followup-8")]
    public void ReplacedEdit_IsSaid()
    {
        // [AC-sweep-e-followup-8]
        string panel = Source("Gui/PartsPanel.cs");
        string said = Member(panel, "private void SayEditReplaced(");
        int replaced = At(said, "|| !OpenFileReplaced(root, models[modelIndex].File)) return;");
        Assert.True(At(said, "if (!edited ||") < replaced && replaced < At(said, "Strings.Parts.BrushEditDropped"));
        // Before the reload; the next frame's RefreshModels then opens the new model.
        Assert.Matches(@"AfterModChange: \(changed, afterReload\) =>\s*\{\s*SayEditReplaced\(\);", panel);
        string save = Member(panel, "private void SaveBrush(");
        Assert.True(At(save, "if (OpenFileReplaced(root, rel))") < At(save, "MeshVolumeService.Apply("));
    }

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-13")]
    [Trait("Plan", "EDGE-sweep-e-followup-14")]
    [Trait("Plan", "EDGE-sweep-e-followup-15")]
    public void SaveWaits_AndIsWaitedFor()
    {
        // [EDGE-sweep-e-followup-13]
        string retarget = Source("Gui/BodyRetargetPanel.cs"), panel = Source("Gui/PartsPanel.cs");
        string start = Member(retarget, "private void StartSave(");
        Assert.True(At(start, "if (ctx.BeforeSave?.Invoke() == false) return;") < At(start, "ctx.SaveMod?.Invoke("));
        Assert.Contains("BeforeSave: BeforeRefitSave,", panel);
        string before = Member(panel, "private bool BeforeRefitSave(");
        int reset = At(before, "editBeforeRefitSave = false;"), vanilla = At(before, "if (vanilla != null) return true;"),
            applying = At(before, "if (applySizesTask != null || shineJob != null)"), flush = At(before, "if (!FlushPending()) return false;"),
            replaced = At(before, "OpenFileReplaced(root,");
        Assert.True(reset < vanilla && vanilla < applying && applying < flush && flush < replaced);
        Assert.True(At(before, "bool edited = brushChangedAt >= 0;") < flush);

        // [EDGE-sweep-e-followup-14] The brush's own save waits too, its edit still owed. The button's own block is in ArmedUndoWiringTests.
        Assert.Contains("saveTask is { IsCompleted: false }", retarget);
        foreach (string method in new[] { "private void RevertBrush(", "private void ApplyToOtherSizes(" })
            Assert.Contains("retarget.SavingInto(modDir)", Member(panel, method));
        string save = Member(panel, "private void SaveBrush(");
        int held = At(save, "if (retarget.SavingInto(modDir))");
        Assert.True(held < At(save, "brushChangedAt = Environment.TickCount64;"));
        Assert.True(held < At(save, "if (!volume.Dirty &&") && held < At(save, "MeshVolumeService.Apply("));
        Assert.Contains("applying || shineJob != null || sizeSet.RunningOn(modDir) || retarget.SavingInto(modDir)", panel);
    }
}
