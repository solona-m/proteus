using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Run alone: the run sets the process-wide GC latency mode, and the harness's tests start size sets of their own in
/// parallel, so a latency check beside them would see theirs.
/// </summary>
[CollectionDefinition(nameof(GcLatencyCollection), DisableParallelization = true)]
public class GcLatencyCollection;

/// <summary>
/// The size set's launch, shared by the Studio's "Make every size" button and the QA test harness: the request it
/// prepares, and that the after-change is posted however a run ends. Always compiled: the Studio depends on it.
/// </summary>
[Collection(nameof(GcLatencyCollection))]
public class SizeSetLaunchTests
{
    private static readonly IPluginLog Log = Substitute.For<IPluginLog>();
    private static readonly Dictionary<string, string> NoMods = new();

    private static SizeSetLaunch.Prepared Prepare(IReadOnlyList<string> keys, Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string?>?>? resolve = null,
                                                  bool yas = true, bool remake = false, bool ends = false, bool piercings = false,
                                                  string? madeOn = null, bool keepHiddenSkin = false, bool pubes = false)
        => SizeSetLaunch.Prepare(NoMods, @"C:\mods", resolve ?? (_ => null), @"C:\mods\Outfit", keys, yas, remake, ends,
                                 piercings, keepHiddenSkin, madeOn, @"C:\config\retired-brush\Outfit", _ => null, Log, pubes);

    [Fact]
    [Trait("Plan", "AC-refit-keep-pubes-3")]
    public void Prepare_carries_pubes()
    {
        // [AC-refit-keep-pubes-3] The panel's choice is copied into the request; the default is off.
        Assert.True(Prepare(["rue"], pubes: true).Request.Pubes);
        Assert.False(Prepare(["rue"]).Request.Pubes);
    }

    [Fact]
    [Trait("Plan", "AC-size-set-keep-skin-1")]
    [Trait("Plan", "EDGE-size-set-keep-skin-2")]
    public void Prepare_carries_keep_hidden_skin()
    {
        // [AC-size-set-keep-skin-1] [EDGE-size-set-keep-skin-2] The panel's choice is copied into the immutable request
        // when the run is prepared; the default is off.
        Assert.True(Prepare(["rue"], keepHiddenSkin: true).Request.KeepHiddenSkin);
        Assert.False(Prepare(["rue"]).Request.KeepHiddenSkin);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-keep-skin-11")]
    public void Request_default_keeps_cutting()
    {
        // [EDGE-size-set-keep-skin-11] The CLI's --size-set and the mod packer build the request without the field.
        Assert.False(new SizeSetRefit.Request("mod", [], true, false, []).KeepHiddenSkin);
    }

    [Fact]
    public void Prepare_RequestMatchesPanelInputs()
    {
        // [EDGE-qa-harness-51] The request is the panel's own: every setting carried, the mod's folder, no bodies yet.
        var asked = new List<string>();
        var prepared = Prepare(["rue", "tbse@women"], paths => { asked.AddRange(paths); return new Dictionary<string, string?>(); },
                               yas: false, remake: true, ends: false, piercings: true, madeOn: "Some Body",
                               keepHiddenSkin: true);
        var r = prepared.Request;
        Assert.True(r.KeepHiddenSkin);
        Assert.Equal(@"C:\mods\Outfit", r.ModRoot);
        Assert.Equal(["rue", "tbse@women"], r.Keys);
        Assert.False(r.Yas);
        Assert.True(r.Remake);
        Assert.False(r.Ends);
        Assert.True(r.Piercings);
        Assert.Equal("Some Body", r.MadeOn);
        Assert.Empty(r.Bodies);
        Assert.NotNull(r.Across);
        Assert.Equal(2, asked.Count);
        Assert.Equal(@"C:\mods", prepared.ModsRoot);
    }

    [Fact]
    public void Prepare_NoMensKeys_NeverAsksForSkeletons()
    {
        // [EDGE-qa-harness-51] Only a men's version needs the collection's skeletons.
        bool asked = false;
        var prepared = Prepare(["rue"], _ => { asked = true; return null; });
        Assert.False(asked);
        Assert.Null(prepared.Request.Across);
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-4")]
    public void Prepare_carries_made_on_size_and_asks_for_skeletons_for_womens_versions() // [AC-shared-model-womens-sizes-4]
    {
        SizeSetLaunch.Prepared With(string? madeOn, string? size, params string[] keys)
            => SizeSetLaunch.Prepare(NoMods, @"C:\mods", _ => new Dictionary<string, string?>(), @"C:\mods\Outfit", keys, true, false,
                                     true, false, false, madeOn, null, _ => null, Log, madeOnSize: size);
        var r = With("Bibo+", "M", "rue@men").Request;
        Assert.Equal(("Bibo+", "M"), (r.MadeOn, r.MadeOnSize));
        Assert.NotNull(r.Across);
        Assert.Null(With(null, "M", "rue").Request.MadeOnSize);   // never a size without its body
        Assert.Null(With("Bibo+", null, "rue").Request.Across);
        Assert.Null(With("Bibo+", null, "tbse@men").Request.Across);
    }


    private sealed class Posts
    {
        public int Count;
        public int? Thread;
        public void Post(Action a)
        {
            Interlocked.Increment(ref Count);
            Thread = Environment.CurrentManagedThreadId;
            a();
        }
    }

    [Fact]
    public async Task Start_RunsPreparedRequest_ResultOf_AfterChangeOnFramework()
    {
        // [AC-qa-harness-8] The run gets the prepared request (with the index's bodies) and its result is ResultOf's.
        var prepared = Prepare(["rue"]);
        SizeSetRefit.Request? ran = null;
        int afterChanges = 0;
        var posts = new Posts();
        var outcome = await SizeSetLaunch.Start(prepared, new BodyModIndex(), null, Log, _ => { }, () => afterChanges++, _ => { },
                                                posts.Post, CancellationToken.None,
                                                (request, runLog, _) => { ran = request; runLog.Touch(); runLog.Notes.Add("left out"); return 3; });
        Assert.NotNull(ran);
        Assert.Equal(prepared.Request.ModRoot, ran!.ModRoot);
        Assert.Equal(3, outcome.Result.Made);
        Assert.Equal(["left out"], outcome.Result.Notes);
        Assert.Equal(SizeSetRefit.Summary.Added, outcome.Result.Summary);
        Assert.Equal(1, posts.Count);
        Assert.Equal(1, afterChanges);
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-1")]
    public async Task Written_AfterChangeOnce()
    {
        // [EDGE-qa-harness-51] [AC-issue-sweep-e-1] Done, with a size written: told once.
        var posts = new Posts();
        await SizeSetLaunch.Start(Prepare(["rue"]), new BodyModIndex(), null, Log, _ => { }, () => { }, _ => { }, posts.Post,
                                  CancellationToken.None, (_, runLog, _) => { runLog.Touch(); return 1; });
        Assert.Equal(1, posts.Count);
    }

    [Theory]
    [Trait("Plan", "AC-issue-sweep-e-1")]
    [InlineData("done")]
    [InlineData("throws")]
    [InlineData("cancelled")]
    public async Task NothingWritten_NoAfterChange(string end)
    {
        // [AC-issue-sweep-e-1] Nothing written, however it ends: Penumbra is not asked to reload the mod.
        using var cts = new CancellationTokenSource();
        var posts = new Posts();
        string? why = null;
        await Settle(SizeSetLaunch.Start(Prepare(["rue"]), new BodyModIndex(), null, Log, _ => { }, () => { }, w => why = w,
                                         posts.Post, cts.Token, (_, _, ct) => End(end, cts, ct)));
        Assert.Equal(0, posts.Count);
        Assert.Null(why);
    }

    [Theory]
    [Trait("Plan", "EDGE-issue-sweep-e-20")]
    [InlineData("done")]
    [InlineData("throws")]
    [InlineData("cancelled")]
    public async Task HeldAtEnd_NoPost_Warns(string end)
    {
        // [EDGE-issue-sweep-e-20] A size written, then meta.json held to the end: no reload, and it is said why.
        using var tmp = TempDir.New();
        File.WriteAllText(Path.Combine(tmp.Path, "meta.json"), "{}");
        var prepared = Prepare(["rue"]);
        prepared = prepared with { Request = prepared.Request with { ModRoot = tmp.Path } };
        using var cts = new CancellationTokenSource();
        var posts = new Posts();
        string? why = null;
        SizeSetLaunch.Outcome? outcome;
        using (new FileStream(Path.Combine(tmp.Path, "meta.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            outcome = await Settle(SizeSetLaunch.Start(prepared, new BodyModIndex(), null, Log, _ => { }, () => { }, w => why = w,
                                                       posts.Post, cts.Token,
                                                       (_, runLog, ct) => { runLog.Touch(); return End(end, cts, ct); }));
        Assert.Equal(0, posts.Count);
        Assert.NotNull(why);
        Assert.Equal(end == "done", outcome != null);
        if (outcome != null) Assert.Contains(why, outcome.Result.Warnings!);
    }

    private static int End(string end, CancellationTokenSource cts, CancellationToken ct)
    {
        if (end == "throws") throw new InvalidOperationException("boom");
        if (end == "cancelled") cts.Cancel();
        ct.ThrowIfCancellationRequested();
        return 1;
    }

    /// <summary>The run's outcome, or null when it threw or was cancelled.</summary>
    private static async Task<SizeSetLaunch.Outcome?> Settle(Task<SizeSetLaunch.Outcome> run)
    {
        try { return await run; }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; }
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-1")]
    public async Task ThrownAfterWrite_Posts()
    {
        // [EDGE-qa-harness-51] [EDGE-issue-sweep-e-1] A run that threw after its first save must still tell Penumbra.
        var posts = new Posts();
        var task = SizeSetLaunch.Start(Prepare(["rue"]), new BodyModIndex(), null, Log, _ => { }, () => { }, _ => { }, posts.Post,
                                       CancellationToken.None, (_, runLog, _) => { runLog.Touch(); throw new InvalidOperationException("boom"); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Equal(1, posts.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-1")]
    public async Task CancelledAfterWrite_Posts()
    {
        // [EDGE-qa-harness-51] [EDGE-issue-sweep-e-1] Stopped mid-run, after a size: told too.
        using var cts = new CancellationTokenSource();
        var posts = new Posts();
        var task = SizeSetLaunch.Start(Prepare(["rue"]), new BodyModIndex(), null, Log, _ => { }, () => { }, _ => { }, posts.Post,
                                       cts.Token, (_, runLog, ct) => { runLog.Touch(); cts.Cancel(); ct.ThrowIfCancellationRequested(); return 0; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(1, posts.Count);
    }

    [Fact]
    public async Task CancelBeforeStart_NoAfterChange_RunNeverCalled()
    {
        // [EDGE-qa-harness-42] A cancel before the worker starts: nothing ran, nothing written, no reload — the Studio's
        // behaviour, kept.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var posts = new Posts();
        bool ran = false;
        var task = SizeSetLaunch.Start(Prepare(["rue"]), new BodyModIndex(), null, Log, _ => { }, () => { }, _ => { }, posts.Post,
                                       cts.Token, (_, _, _) => { ran = true; return 0; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.False(ran);
        Assert.Equal(0, posts.Count);
    }

    [Fact]
    public async Task GcLatencyRestored_ThrowingPostHarmless()
    {
        // [EDGE-qa-harness-51] The run lowers GC latency for itself only; a throwing post never escapes the worker.
        var before = System.Runtime.GCSettings.LatencyMode;
        System.Runtime.GCLatencyMode during = before;
        await SizeSetLaunch.Start(Prepare(["rue"]), new BodyModIndex(), null, Log, _ => { }, () => { }, _ => { },
                                  _ => throw new ObjectDisposedException("framework"), CancellationToken.None,
                                  (_, runLog, _) => { runLog.Touch(); during = System.Runtime.GCSettings.LatencyMode; return 0; });
        Assert.Equal(System.Runtime.GCLatencyMode.SustainedLowLatency, during);
        Assert.Equal(before, System.Runtime.GCSettings.LatencyMode);
    }
}
