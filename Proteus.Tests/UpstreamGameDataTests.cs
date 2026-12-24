using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Proteus.Services;
using Xunit;
using K = Proteus.Services.SecondSkinService.BodySourceKind;

namespace Proteus.Tests;

/// <summary>
/// #63: vanilla hands we republish smoothed never settled (a game-data answer was counted as missed), so they were
/// re-primed every composite, warned "ResolvePlayer returned our own managed file", and could be cut from our own
/// smoothed output. A republished body with no mod file behind it now settles as game data — and only that.
/// </summary>
public class UpstreamGameDataTests
{
    private const string Glv = "chara/equipment/e0000/model/c0201e0000_glv.mdl";
    private static readonly Dictionary<string, string> None = new(StringComparer.OrdinalIgnoreCase);

    [Fact]
    [Trait("Plan", "AC-issue-sweep-b-6")]
    [Trait("Plan", "EDGE-issue-sweep-b-15")]
    [Trait("Plan", "EDGE-issue-sweep-b-16")]
    [Trait("Plan", "EDGE-issue-sweep-b-17")]
    [Trait("Plan", "EDGE-issue-sweep-b-30")]
    public void Prime_settles_game_data_only_for_unnamed_republished_bodies()
    {
        var settled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Glv] = @"E:\mods\Hands\glv.mdl" };
        Assert.Equal((@"E:\mods\Hands\glv.mdl", true), CompositorService.PrimeResult(Glv, settled, false, true, false));
        Assert.Equal((Glv, true), CompositorService.PrimeResult(Glv, None, settledAsGameData: true, gameDataMaySettle: true, namesModFile: false));
        Assert.Equal((null, false), CompositorService.PrimeResult(Glv, None, true, true, namesModFile: true));   // a false echo
        const string mtrl = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl";
        Assert.Equal((null, false), CompositorService.PrimeResult(mtrl, None, true, CompositorService.GameDataMaySettle(mtrl, false), false));   // as today
        Assert.Equal((null, false), CompositorService.PrimeResult(Glv, None, settledAsGameData: false, true, false));   // timed out
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-b-6")]
    [Trait("Plan", "EDGE-issue-sweep-b-30")]
    [Trait("Plan", "EDGE-issue-sweep-b-33")]
    public void Names_mod_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "proteus-names-" + Guid.NewGuid().ToString("N"));
        var mods = Path.Combine(root, "mods");
        Directory.CreateDirectory(Path.Combine(mods, "Hands"));
        try
        {
            var inside = Path.Combine(mods, "Hands", "glv.mdl");
            var outside = Path.Combine(root, "elsewhere.mdl");
            File.WriteAllBytes(inside, [1]);
            File.WriteAllBytes(outside, [1]);
            Assert.True(CompositorService.NamesModFile(Glv, inside, null, mods, File.Exists));
            Assert.True(CompositorService.NamesModFile(Glv, null, inside, mods, File.Exists));
            Assert.False(CompositorService.NamesModFile(Glv, null, null, mods, File.Exists));
            Assert.False(CompositorService.NamesModFile(Glv, Glv, null, mods, _ => true));   // the shell's echoed game path
            Assert.False(CompositorService.NamesModFile(Glv, outside, null, mods, File.Exists));
            Assert.False(CompositorService.NamesModFile(Glv, inside, null, null, File.Exists));
            File.Delete(inside);
            Assert.False(CompositorService.NamesModFile(Glv, inside, null, mods, File.Exists));   // removed since
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-b-6")]
    [Trait("Plan", "EDGE-issue-sweep-b-33")]
    public void Vanilla_part_with_echoed_remembered_disk_settles_as_game_data()
    {
        bool named = CompositorService.NamesModFile(Glv, Glv, null, @"E:\mods", _ => true);
        Assert.False(named);
        Assert.Equal((Glv, true), CompositorService.PrimeResult(Glv, None, true, true, named));
        Assert.Equal(Glv, CompositorService.SettledAnswer(Glv, true, Glv, _ => false, _ => false));
        Assert.Equal(K.Settled, SecondSkinService.ChooseBodySource(true, hasSettled: true, true, true));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-b-6")]
    [Trait("Plan", "EDGE-issue-sweep-b-20")]
    public void Masked_answer()
    {
        Assert.Equal((@"E:\mods\Hands\glv.mdl", false), CompositorService.MaskedAnswer(Glv, @"E:\mods\Hands\glv.mdl", _ => true));
        Assert.Equal(((string?)null, false), CompositorService.MaskedAnswer(Glv, Glv, _ => true));   // game data, quietly
        Assert.Equal(((string?)null, true), CompositorService.MaskedAnswer(Glv, null, _ => true));
        Assert.Equal(((string?)null, true), CompositorService.MaskedAnswer(Glv, @"E:\mods\gone.mdl", _ => false));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-b-6")]
    [Trait("Plan", "EDGE-issue-sweep-b-18")]
    public void Settled_answer()
    {
        const string disk = @"E:\mods\Hands\glv.mdl";
        Assert.Equal(disk, CompositorService.SettledAnswer(Glv, true, disk, _ => true, _ => false));
        Assert.Equal(Glv, CompositorService.SettledAnswer(Glv, true, Glv, _ => false, _ => false));
        Assert.Null(CompositorService.SettledAnswer(Glv, false, disk, _ => true, _ => false));   // cleared by InvalidateUpstreamCache
        Assert.Null(CompositorService.SettledAnswer(Glv, true, disk, _ => true, _ => true));   // our own output
        Assert.Null(CompositorService.SettledAnswer(Glv, true, disk, _ => false, _ => false));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-b-6")]
    [Trait("Plan", "EDGE-issue-sweep-b-16")]
    [Trait("Plan", "EDGE-issue-sweep-b-20")]
    public void Upstream_wiring()
    {
        var up = Source("Services/CompositorService.Upstream.cs");
        Assert.Contains("PrimeResult(p, settled, gameData, GameDataMaySettle(p, republishedBodies.Contains(p)),", up);
        Assert.Contains("NamesModFile(p, remembered, keptSource, modsRoot, File.Exists)", up);
        Assert.Contains("&& ModFolderOf(c, modsRoot) != null", up);
        Assert.Contains("else _upstreamIsGameData[p] = 0;", up);   // MaterialComposite's game-data flag unchanged
        Assert.Contains("MaskedAnswer(gamePath,", up);
        Assert.Contains("SettledAnswer(gamePath, _upstreamSettled.ContainsKey(gamePath)", up);
        int miss = up.IndexOf("missed++;", StringComparison.Ordinal);
        Assert.True(miss > up.IndexOf("if (isSettled && memo is { } disk)", StringComparison.Ordinal), "missed only on the not-settled branch");
        Assert.Contains("ResolveUpstream(p, bookkeeping: true)", Source("Services/CompositorService.Events.cs"));
    }

    // ── #70: vanilla skin textures we composite from settle as game data on the second game-data prime ──────────────

    private const string Base = "chara/human/c0201/obj/body/b0001/texture/c0201b0001_base.tex";

    [Fact]
    [Trait("Plan", "AC-issue-sweep-c-11")]
    public void Prime_settles_vanilla_textures_on_the_second_game_data_prime()
    {
        Assert.True(CompositorService.GameDataMaySettle(Base, false));
        // First game-data prime since the change: missed, and marked.
        Assert.Equal((null, false), CompositorService.PrimeResult(Base, None, true, true, false, sawGameDataBefore: false));
        Assert.True(CompositorService.TexGameDataMarkAfter(Base, settledNow: false, true, false));
        // Second: settled as game data (the memo is the game path), the mark consumed — and the answer is quiet.
        Assert.Equal((Base, true), CompositorService.PrimeResult(Base, None, true, true, false, sawGameDataBefore: true));
        Assert.False(CompositorService.TexGameDataMarkAfter(Base, settledNow: true, true, false));
        Assert.Equal(((string?)null, false), CompositorService.MaskedAnswer(Base, Base, _ => true));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-31")]
    public void Prime_does_not_settle_a_texture_named_by_a_mod_file()
    {
        Assert.Equal((null, false), CompositorService.PrimeResult(Base, None, true, true, namesModFile: true, sawGameDataBefore: true));
        Assert.False(CompositorService.TexGameDataMarkAfter(Base, false, true, namesModFile: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-32")]
    public void Materials_keep_missing_and_the_status_window_hides_game_data()
    {
        const string mtrl = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl";
        Assert.False(CompositorService.GameDataMaySettle(mtrl, false));
        Assert.Equal((null, false), CompositorService.PrimeResult(mtrl, None, true, false, false, sawGameDataBefore: true));
        Assert.False(CompositorService.TexGameDataMarkAfter(mtrl, false, true, false));
        var up = Source("Services/CompositorService.Upstream.cs");
        Assert.Contains("else _upstreamIsGameData[p] = 0;", up);
        Assert.Contains("&& !string.Equals(kv.Key, kv.Value, StringComparison.OrdinalIgnoreCase))   // game data: no mod behind it", up);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-33")]
    public void A_timed_out_texture_prime_is_missed_and_drops_the_mark()
    {
        Assert.Equal((null, false), CompositorService.PrimeResult(Base, None, settledAsGameData: false, true, false, sawGameDataBefore: true));
        Assert.False(CompositorService.TexGameDataMarkAfter(Base, false, settledAsGameData: false, false));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-34")]
    public void Texture_named_by_last_composite_is_not_settled_after_invalidation()
    {
        var root = Path.Combine(Path.GetTempPath(), "proteus-tex-" + Guid.NewGuid().ToString("N"));
        var mods = Path.Combine(root, "mods");
        Directory.CreateDirectory(Path.Combine(mods, "Skin"));
        try
        {
            // The memo was cleared by the mod change; the last composite read the texture from a mod that is still there.
            var lastRead = Path.Combine(mods, "Skin", "base.tex");
            File.WriteAllBytes(lastRead, [1]);
            bool named = CompositorService.NamesModFile(Base, lastRead, null, mods, File.Exists);
            Assert.True(named);
            Assert.Equal((null, false), CompositorService.PrimeResult(Base, None, true, true, named, sawGameDataBefore: true));
        }
        finally { Directory.Delete(root, true); }
        var up = Source("Services/CompositorService.Upstream.cs");
        Assert.Contains("lastUpstreams.TryGetValue(p, out var lr) ? lr : null;", up);
        Assert.Contains("named = NamesModFile(p, lastRead, null, modsRoot, File.Exists);", up);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-30")]
    [Trait("Plan", "EDGE-issue-sweep-c-48")]
    public void Invalidation_clears_the_texture_marks()
    {
        // Vanilla settled; a texture mod enabled (invalidate: every mark cleared); one game-data echo → not settled.
        var ev = Source("Services/CompositorService.Events.cs");
        // The invalidation marks; the next prime renews, which clears them (#248).
        Assert.Contains("Interlocked.Exchange(ref _upstreamsStale, 1)",
                        IssueSweepEWiringTests.Member(ev, "private void InvalidateUpstreamCache("));
        var body = IssueSweepEWiringTests.Member(ev, "private void RenewUpstreams(");
        Assert.Contains("_texGameDataSeen.Clear();", body);
        Assert.Contains("RenewSources(_upstreamByGamePath, _upstreamUnsettled, masked);", body);
        Assert.Contains("if (Interlocked.Exchange(ref _upstreamsStale, 0) != 0) RenewUpstreams(",
                        Source("Services/CompositorService.Upstream.cs"));
        bool sawBefore = false;   // cleared
        Assert.Equal((null, false), CompositorService.PrimeResult(Base, None, true, true, false, sawBefore));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-47")]
    public void Disabled_texture_mod_settles_on_the_composite_after_next()
    {
        // The mod is switched off (invalidate). Prime 1: game data, marked. Prime 2: game data again, settled.
        bool mark = false;
        var (_, first) = CompositorService.PrimeResult(Base, None, true, true, false, mark);
        mark = CompositorService.TexGameDataMarkAfter(Base, first, true, false);
        Assert.False(first);
        Assert.True(mark);
        var (memo, second) = CompositorService.PrimeResult(Base, None, true, true, false, mark);
        Assert.True(second);
        Assert.Equal(Base, memo);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-47")]
    public void A_mod_file_prime_clears_the_mark()
    {
        var disk = Path.Combine(Path.GetTempPath(), "mods", "Skin", "base.tex");
        var settled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Base] = disk };
        var (memo, ok) = CompositorService.PrimeResult(Base, settled, false, true, false, sawGameDataBefore: true);
        Assert.True(ok);
        Assert.Equal(disk, memo);
        Assert.False(CompositorService.TexGameDataMarkAfter(Base, ok, false, false));
        // Bodies still settle on their first game-data prime (#63 unchanged).
        Assert.Equal((Glv, true), CompositorService.PrimeResult(Glv, None, true, true, false, sawGameDataBefore: false));
    }

    // ── #147: a marked texture's game-data read between its two primes is Debug, not a Warning ──────────────────────

    private const string FaceMask = "chara/human/c0201/obj/face/f0001/texture/c0201f0001_fac_mask.tex";
    private const string Mtrl = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl";
    private const string RingMdl = "chara/accessory/a0031/model/c0201a0031_ril.mdl";
    private static readonly bool[] Both = [false, true];

    private static CompositorService.MaskedLog Log(bool own, bool warn, bool bookkeeping, bool mark)
        => CompositorService.MaskedAnswerLog(own, warn, bookkeeping, mark);

    /// <summary><c>ResolveUpstreamCore</c>'s body, cut at the first member after it.</summary>
    private static string ResolveCore()
    {
        var up = Source("Services/CompositorService.Upstream.cs");
        int from = up.IndexOf("private string? ResolveUpstreamCore(", StringComparison.Ordinal);
        int to = up.IndexOf("private static readonly TimeSpan PrimeLiveTimeout", StringComparison.Ordinal);
        Assert.True(from >= 0, "no ResolveUpstreamCore");
        Assert.True(to > from, "PrimeLiveTimeout missing or before ResolveUpstreamCore");
        return up[from..to];
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-1")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-1")]
    public void Marked_game_data_texture_logs_debug_not_warning()
    {
        Assert.Equal(CompositorService.MaskedLog.AwaitingGameDataDebug, Log(true, true, false, true));

        // The #147 sequence on the face mask: its first prime since a change misses and marks it ...
        Assert.Equal(((string?)null, false), CompositorService.PrimeResult(FaceMask, None, settledAsGameData: true,
            CompositorService.GameDataMaySettle(FaceMask, false), namesModFile: false, sawGameDataBefore: false));
        bool mark = CompositorService.TexGameDataMarkAfter(FaceMask, settledNow: false, settledAsGameData: true, namesModFile: false);
        Assert.True(mark);
        // ... so the same composite's resolve finds our output and no memo: game data, logged at Debug.
        var (disk, warn) = CompositorService.MaskedAnswer(FaceMask, null, _ => true);
        Assert.Null(disk);
        Assert.Equal(CompositorService.MaskedLog.AwaitingGameDataDebug, Log(true, warn, false, mark));
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-2")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-2")]
    public void Unmarked_own_output_still_warns()
    {
        Assert.Equal(CompositorService.MaskedLog.Warning, Log(true, true, false, false));
        bool mtrlMark = CompositorService.TexGameDataMarkAfter(Mtrl, false, true, false);
        Assert.False(mtrlMark);
        Assert.Equal(CompositorService.MaskedLog.Warning, Log(true, true, false, mtrlMark));
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-2")]
    public void Warning_text_unchanged()
    {
        var up = Source("Services/CompositorService.Upstream.cs");
        Assert.Contains("\"[Proteus] ResolvePlayer returned our own managed file for {0} and no upstream is \"", up);
        Assert.Contains("\"known — falling back to game data\"", up);
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-2")]
    public void Unresolved_information_line_unchanged()
    {
        var up = Source("Services/CompositorService.Upstream.cs");
        int prime = up.IndexOf("private List<string> PrimeUpstreamCache(", StringComparison.Ordinal);
        Assert.True(prime >= 0, "no PrimeUpstreamCache");
        Assert.True(up.IndexOf("still unresolved (will composite on game data, retrying next composite)", prime,
                               StringComparison.Ordinal) > prime);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-3")]
    public void Timed_out_texture_still_warns()
    {
        bool mark = CompositorService.TexGameDataMarkAfter(Base, false, settledAsGameData: false, false);
        Assert.False(mark);
        Assert.Equal(CompositorService.MaskedLog.Warning, Log(true, true, false, mark));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-4")]
    public void Named_echo_texture_still_warns()
    {
        bool mark = CompositorService.TexGameDataMarkAfter(Base, false, true, namesModFile: true);
        Assert.False(mark);
        Assert.Equal(CompositorService.MaskedLog.Warning, Log(true, true, false, mark));
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-4")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-5")]
    public void Bookkeeping_wins_over_the_mark()
    {
        Assert.Equal(CompositorService.MaskedLog.BookkeepingDebug, Log(true, true, true, true));
        Assert.Equal(CompositorService.MaskedLog.BookkeepingDebug, Log(true, true, true, false));
        Assert.Contains("(recorded later)", Source("Services/CompositorService.Upstream.cs"));
        Assert.Contains("ResolveUpstream(p, bookkeeping: true)", Source("Services/CompositorService.Events.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-6")]
    public void Quiet_masked_answer_logs_nothing()
    {
        foreach (bool b in Both)
            foreach (bool m in Both)
                Assert.Equal(CompositorService.MaskedLog.None, Log(true, false, b, m));
        var (_, warn) = CompositorService.MaskedAnswer(Base, Base, _ => true);   // settled as game data
        Assert.Equal(CompositorService.MaskedLog.None, Log(true, warn, false, true));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-7")]
    public void Null_resolve_logs_nothing()
    {
        foreach (bool b in Both)
            foreach (bool m in Both)
                Assert.Equal(CompositorService.MaskedLog.None, Log(false, true, b, m));
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-3")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-9")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-10")]
    public void Returned_base_is_unchanged()
    {
        // MaskedAnswer as before: a face mod's own mask (a live mod-file memo) is still read; a deleted memo reads game data.
        const string modMask = @"E:\mods\Face\fac_mask.tex";
        var (live, liveWarn) = CompositorService.MaskedAnswer(FaceMask, modMask, _ => true);
        Assert.Equal((modMask, false), (live, liveWarn));
        Assert.Equal(CompositorService.MaskedLog.None, Log(true, liveWarn, false, true));
        Assert.Equal(((string?)null, true), CompositorService.MaskedAnswer(FaceMask, @"E:\mods\gone.tex", _ => false));
        Assert.Equal(CompositorService.MaskedLog.AwaitingGameDataDebug, Log(true, true, false, true));
        // A mod's mask settles on its first prime: no second prime needed.
        var settled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [FaceMask] = modMask };
        Assert.Equal((modMask, true), CompositorService.PrimeResult(FaceMask, settled, false, true, false, sawGameDataBefore: false));

        // The resolve's order: the upstream is returned before the log choice, and the log choice returns nothing.
        var core = ResolveCore();
        const string call = "MaskedAnswerLog(disk != null, warn, bookkeeping, _texGameDataSeen.ContainsKey(gamePath))";
        int ifUp = core.IndexOf("if (upstream != null)", StringComparison.Ordinal);
        int retUp = core.IndexOf("return upstream;", StringComparison.Ordinal);
        int at = core.IndexOf(call, StringComparison.Ordinal);
        Assert.True(ifUp >= 0 && retUp > ifUp, "upstream returned first");
        Assert.True(at > retUp, "the log choice comes after");
        int retNull = core.IndexOf("return null;", at, StringComparison.Ordinal);
        Assert.True(retNull > at, "return null after the log choice");
        Assert.Equal(retNull, core.LastIndexOf("return", StringComparison.Ordinal));
        // No return of any kind between the log choice and that last return null (the trailing space skips "returned").
        Assert.Equal(retNull, core.IndexOf("return ", at, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "AC-gh147-mask-game-data-log-5")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-8")]
    [Trait("Plan", "EDGE-gh147-mask-game-data-log-11")]
    public void Resolve_wiring_reads_the_game_data_mark()
    {
        var core = ResolveCore();
        Assert.Contains("MaskedAnswerLog(disk != null, warn, bookkeeping, _texGameDataSeen.ContainsKey(gamePath))", core);
        Assert.Contains("the next prime decides", core);
        // Not "first prime since the last change": after a mod that named the file is switched off, the mark comes a
        // prime later (QA of build 1528).
        Assert.DoesNotContain("first prime since the last change", core);
        Assert.DoesNotContain("settles as game data on the next prime", core);
        Assert.DoesNotContain("the next prime confirms it", core);
        Assert.Contains("_texGameDataSeen.Clear();", Source("Services/CompositorService.Events.cs"));
        // Materials and append-host models are never marked, so they keep the Warning.
        Assert.False(CompositorService.TexGameDataMarkAfter(Mtrl, false, true, false));
        Assert.False(CompositorService.TexGameDataMarkAfter(RingMdl, false, true, false));
        // Any marked texture is quieted the same way, not only the face mask.
        Assert.True(CompositorService.TexGameDataMarkAfter(Base, false, true, false));
    }

    private static string Source(string relative, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", relative));
}
