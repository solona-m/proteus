using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Copy Logs' picture over a fake game: taken only while the HUD reads hidden, and the HUD always back. The zip is posted
/// publicly and a picture can't be scrubbed, so "no picture" is always the safe answer.
/// </summary>
public class GameScreenshotTests
{
    // Short: nothing has to happen before it runs out. Enough: the capture must first get as far as the test needs, on a busy machine too.
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(150), Enough = TimeSpan.FromSeconds(1.5), Long = TimeSpan.FromSeconds(20);

    private sealed class Frame(Fake game) : ICapturedFrame
    {
        public int Disposed;
        public RawFrame Raw = new(2, 2, 8, FramePng.B8G8R8A8Unorm, new byte[16]);
        public Func<Task>? OnRead;

        public async Task<RawFrame> Read(int? maxSide, CancellationToken ct)
        {
            game.Calls.Enqueue($"read {maxSide}, HUD {(game.Hud ? "back" : "hidden")}");
            if (OnRead != null) await OnRead();
            return Raw;
        }

        public void Dispose() => Interlocked.Increment(ref Disposed);
    }

    /// The framework thread is whoever calls Step; nothing queued runs before that.
    private sealed class Fake : IScreenshotGame
    {
        private readonly ConcurrentQueue<Action> queue = new();
        private volatile bool onFramework;

        public readonly ConcurrentQueue<string> Calls = new();
        public volatile bool Hud = true;
        public bool IgnoresHide, FailsUpdates, Drawing = true;
        public int FailsShow;   // how many times showing the HUD throws
        public string? Refuse;
        public int Updates, Frames;
        public Action<int>? OnUpdate;
        public Action? OnHide, OnNotNow;
        public Func<Task>? OnTake;
        public readonly Frame Taken;

        public Fake() => Taken = new Frame(this);

        public bool OnFrameworkThread => onFramework;
        public int DrawnFrames => Frames;
        public string? NotNow() { OnNotNow?.Invoke(); return Refuse; }

        public bool HudVisible
        {
            get => Hud;
            set
            {
                Calls.Enqueue(value ? "show" : "hide");
                if (!value && IgnoresHide) return;
                if (value && FailsShow > 0) { FailsShow--; throw new InvalidOperationException("x"); }
                Hud = value;
                if (!value) OnHide?.Invoke();
            }
        }

        public Task<T> Run<T>(Func<T> f)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Enqueue(() =>
            {
                try { done.SetResult(f()); }
                catch (Exception e) { done.SetException(e); }
            });
            return done.Task;
        }

        public Task<T> NextUpdate<T>(Func<T> f) => FailsUpdates ? Task.FromException<T>(new InvalidOperationException("x")) : Run(f);

        public async Task<ICapturedFrame> Take(CancellationToken ct)
        {
            Calls.Enqueue($"take at {Updates}");
            if (OnTake != null) await OnTake();
            return Taken;
        }

        /// One framework update: what was queued before it runs.
        public void Step()
        {
            onFramework = true;
            try
            {
                Updates++;
                if (Drawing) Frames++;
                OnUpdate?.Invoke(Updates);
                for (int n = queue.Count; n > 0 && queue.TryDequeue(out var a); n--) a();
            }
            finally { onFramework = false; }
        }

        public void StepUntil(Func<bool> done)
        {
            var limit = Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(limit.Elapsed < Long, "the fake game never got there");
                Step();
                Thread.Sleep(1);
            }
        }

        public (byte[]? Png, string? Why) Drive(Task<(byte[]? Png, string? Why)> shot)
        {
            StepUntil(() => shot.IsCompleted);
            for (int i = 0; i < 3; i++) Step();   // the queued put-back
            return shot.Result;
        }

        public bool EverHid => Calls.Contains("hide");
    }

    private static GameScreenshot On(Fake game, TimeSpan? hidden = null, TimeSpan? read = null) => new(game, hidden ?? Long, read ?? Long);

    // [AC-copy-logs-settings-12]
    [Fact]
    public void The_frame_is_taken_only_while_the_HUD_reads_hidden()
    {
        var game = new Fake();
        int hiddenAt = 0;
        game.OnHide = () => hiddenAt = game.Updates;
        var (png, why) = game.Drive(On(game).TakeAsync());

        Assert.Null(why);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png![..4]);
        var calls = game.Calls.ToList();
        Assert.Equal(4, calls.Count);
        Assert.Equal("hide", calls[0]);
        Assert.StartsWith("take at ", calls[1]);
        Assert.Equal("show", calls[2]);
        Assert.Equal($"read {GameScreenshot.MaxSide}, HUD back", calls[3]);
        Assert.True(int.Parse(calls[1]["take at ".Length..]) - hiddenAt >= GameScreenshot.WaitUpdates, "taken before the HUD had gone");
        Assert.Equal(1, game.Taken.Disposed);
    }

    // [AC-copy-logs-settings-13] [EDGE-copy-logs-settings-34]
    [Theory]
    [InlineData("nothing goes wrong")]
    [InlineData("hiding throws half way")]
    [InlineData("an update throws")]
    [InlineData("the take throws")]
    [InlineData("the take never ends")]
    [InlineData("the game stalls while hidden")]
    [InlineData("the read throws")]
    [InlineData("the read never ends")]
    [InlineData("a bad frame")]
    [InlineData("logged out meanwhile")]
    [InlineData("showing it throws the first time")]
    public void The_HUD_comes_back_however_the_capture_ends(string how)
    {
        var game = new Fake();
        var never = new TaskCompletionSource();
        bool endless = how.Contains("never") || how.Contains("stalls");
        switch (how)
        {
            case "hiding throws half way": game.OnHide = () => throw new InvalidOperationException("x"); break;
            case "an update throws": game.FailsUpdates = true; break;
            case "the take throws": game.OnTake = () => throw new InvalidOperationException(@"C:\Users\jane"); break;
            case "the take never ends": game.OnTake = () => never.Task; break;
            case "the read throws": game.Taken.OnRead = () => throw new InvalidOperationException(@"C:\Users\jane"); break;
            case "the read never ends": game.Taken.OnRead = () => never.Task; break;
            case "a bad frame": game.Taken.Raw = new RawFrame(2, 2, 8, 1234, new byte[16]); break;
            case "showing it throws the first time": game.FailsShow = 1; break;
            case "logged out meanwhile": game.OnHide = () => game.Refuse = "no character was logged in"; break;
        }
        bool read = how == "the read never ends";
        var shot = On(game, endless && !read ? Enough : Long, read ? Short : Long).TakeAsync();
        if (how == "the game stalls while hidden")
        {
            game.StepUntil(() => game.EverHid);
            Assert.True(shot.Wait(Long));   // no update runs, yet it ends
            Assert.False(game.Hud);
        }
        var (png, why) = game.Drive(shot);

        Assert.True(game.EverHid);
        Assert.True(game.Hud, "the HUD stayed hidden");
        bool works = how is "nothing goes wrong";
        if (how == "logged out meanwhile") Assert.Equal(game.Refuse, why);   // the frame may already show what comes after
        Assert.Equal(works, png != null);
        Assert.Equal(works, why == null);
        Assert.DoesNotContain("jane", why ?? "");
    }

    // [EDGE-copy-logs-settings-29]
    [Fact]
    public void A_HUD_the_player_hid_stays_hidden()
    {
        var game = new Fake { Hud = false };
        var shooter = On(game);
        Assert.NotNull(game.Drive(shooter.TakeAsync()).Png);
        shooter.Dispose();
        Assert.False(game.Hud);
        Assert.DoesNotContain("show", game.Calls);
        Assert.False(game.EverHid);
    }

    // [EDGE-copy-logs-settings-30]
    [Theory]
    [InlineData(0)]                  // the switch does nothing
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]                  // back at the n-th update after the hide
    [InlineData(-1)]                 // back while the frame is taken
    public void A_visible_HUD_means_no_picture(int when)
    {
        var game = new Fake { IgnoresHide = when == 0 };
        int hiddenAt = int.MaxValue - 100;
        game.OnHide = () => hiddenAt = game.Updates;
        if (when > 0) game.OnUpdate = u => { if (u >= hiddenAt + when) game.Hud = true; };
        if (when < 0) game.OnTake = () => { game.Hud = true; return Task.CompletedTask; };

        var (png, why) = game.Drive(On(game).TakeAsync());

        Assert.Null(png);
        Assert.Contains("HUD", why);
        Assert.True(game.Hud);
        if (when >= 0) Assert.DoesNotContain(game.Calls, c => c.StartsWith("take"));
        else Assert.Equal(1, game.Taken.Disposed);
    }

    // [EDGE-copy-logs-settings-31] The live conditions behind each reason: see ScreenshotGame.NotNow.
    [Theory]
    [InlineData("no character was logged in")]
    [InlineData("a loading screen, a cutscene or a logout was under way")]
    public void No_picture_outside_play(string state)
    {
        var game = new Fake { Refuse = state };
        Assert.Equal((null, state), game.Drive(On(game).TakeAsync()));
        Assert.Empty(game.Calls);
    }

    // [EDGE-copy-logs-settings-31]
    [Fact]
    public void Loading_cutscenes_and_logging_out_are_the_refused_states()
    {
        var flags = Interop.ScreenshotGame.NoPicture.Select(f => f.ToString()).ToList();
        foreach (var name in new[] { "BetweenAreas", "BetweenAreas51", "LoggingOut", "OccupiedInCutSceneEvent", "WatchingCutscene", "WatchingCutscene78" })
            Assert.Contains(name, flags);
    }

    /// A capture whose limit ran out while its frame was being taken. On a busy machine the limit can run out before the
    /// frame is asked for, and then there is no late frame to wait for: that one is done again with twice the time.
    private static (Fake Game, TaskCompletionSource Late, (byte[]? Png, string? Why) Result) TimedOutInTheTake(bool hud)
    {
        for (var limit = Enough; ; limit *= 2)
        {
            var game = new Fake { Hud = hud };
            var late = new TaskCompletionSource();
            game.OnTake = () => late.Task;
            var result = game.Drive(On(game, limit).TakeAsync());
            if (game.Calls.Any(c => c.StartsWith("take", StringComparison.Ordinal))) return (game, late, result);
            Assert.True(limit < Long / 2, "the capture never got as far as taking a frame");
        }
    }

    // [EDGE-copy-logs-settings-32] [EDGE-copy-logs-settings-41] The fake ignores the token, as a capture may.
    [Fact]
    public void A_frame_that_never_comes_gives_up_and_a_late_frame_is_disposed()
    {
        var (game, late, (png, why)) = TimedOutInTheTake(hud: true);
        Assert.Null(png);
        Assert.Contains("too slowly", why);
        Assert.True(game.Hud);
        Assert.Equal(0, game.Taken.Disposed);

        late.SetResult();
        game.StepUntil(() => Volatile.Read(ref game.Taken.Disposed) > 0);
        Assert.Equal(1, game.Taken.Disposed);
        Assert.True(game.Hud);
    }

    // [EDGE-copy-logs-settings-41] [EDGE-copy-logs-settings-29] With the HUD hidden by the player nothing rejects the late
    // frame, so the gate's own disposer must free it.
    [Fact]
    public void A_late_frame_is_disposed_when_the_player_hid_the_HUD_too()
    {
        var (game, late, (png, _)) = TimedOutInTheTake(hud: false);
        Assert.Null(png);
        late.SetResult();
        game.StepUntil(() => Volatile.Read(ref game.Taken.Disposed) > 0);
        Assert.Equal(1, game.Taken.Disposed);
        Assert.False(game.Hud);
    }

    // [EDGE-copy-logs-settings-33]
    [Fact]
    public void A_late_hide_does_nothing()
    {
        var game = new Fake();
        var shot = On(game, Short).TakeAsync();
        Assert.True(shot.Wait(Long));   // the framework thread never answered
        for (int i = 0; i < 20; i++) game.Step();
        Assert.Null(shot.Result.Png);
        Assert.Empty(game.Calls);
        Assert.True(game.Hud);
    }

    // [EDGE-copy-logs-settings-34]
    [Fact]
    public void Dispose_puts_the_HUD_back()
    {
        var game = new Fake();
        var shooter = On(game);
        var shot = shooter.TakeAsync();
        game.StepUntil(() => game.EverHid);
        game.OnUpdate = _ => { game.OnUpdate = null; shooter.Dispose(); };   // on the framework thread, as Dalamud unloads
        game.Step();
        Assert.True(game.Hud);
        shooter.Dispose();
        Assert.Null(game.Drive(shot).Png);
        Assert.Single(game.Calls, "show");
        Assert.True(game.Hud);
    }

    // [AC-copy-logs-settings-13] Both put-backs of the capture failed: unloading is the last chance.
    [Fact]
    public void Dispose_puts_back_a_HUD_the_finished_capture_could_not()
    {
        var game = new Fake { FailsShow = 2 };
        var shooter = On(game);
        game.Drive(shooter.TakeAsync());
        Assert.False(game.Hud);
        var disposing = Task.Run(shooter.Dispose);
        game.StepUntil(() => disposing.IsCompleted);
        Assert.True(game.Hud);
    }

    // [EDGE-copy-logs-settings-40]
    [Fact]
    public void Dispose_before_the_queued_hide_runs_means_no_hide()
    {
        var game = new Fake();
        var shooter = On(game);
        var shot = shooter.TakeAsync();
        shooter.Dispose();
        Assert.Null(game.Drive(shot).Png);
        Assert.False(game.EverHid);
    }

    // [EDGE-copy-logs-settings-40]
    [Fact]
    public void A_hide_running_while_Dispose_is_called_is_undone()
    {
        var game = new Fake();
        var shooter = On(game);
        Task? disposing = null;
        // Past the disposed check, before the HUD is touched.
        game.OnNotNow = () =>
        {
            disposing = Task.Run(shooter.Dispose);
            Thread.Sleep(50);
        };
        var shot = shooter.TakeAsync();
        Assert.Null(game.Drive(shot).Png);
        Assert.True(disposing!.Wait(Long));
        Assert.True(game.EverHid);
        Assert.True(game.Hud);
    }

    // [EDGE-copy-logs-settings-36]
    [Theory]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(3440, 1440, 1920, 804)]
    [InlineData(1080, 1920, 1080, 1920)]
    [InlineData(2160, 3840, 1080, 1920)]
    [InlineData(1280, 720, 1280, 720)]
    [InlineData(40000, 1, 1920, 1)]
    public void The_picture_fits_1920(int w, int h, int fitW, int fitH)
        => Assert.Equal((fitW, fitH), GameScreenshot.Fit(w, h, GameScreenshot.MaxSide));

    // [EDGE-copy-logs-settings-37]
    [Theory]
    [InlineData(1234, 16)]                          // a format it does not know
    [InlineData(FramePng.B8G8R8A8Unorm, 5)]         // too short
    public void A_bad_frame_is_a_reason(int format, int bytes)
    {
        var game = new Fake();
        game.Taken.Raw = new RawFrame(2, 2, 8, format, new byte[bytes]);
        Assert.Equal((null, "the frame came back unreadable"), game.Drive(On(game).TakeAsync()));
    }

    // [EDGE-copy-logs-settings-39]
    [Fact]
    public void No_picture_when_minimised_or_not_drawing()
    {
        var minimised = new Fake { Refuse = "the game was minimised" };
        Assert.Equal("the game was minimised", minimised.Drive(On(minimised).TakeAsync()).Why);
        Assert.Empty(minimised.Calls);

        var still = new Fake { Drawing = false };
        var (png, why) = still.Drive(On(still, Enough).TakeAsync());
        Assert.Null(png);
        Assert.NotNull(why);
        Assert.Equal(["hide", "show"], still.Calls);
        Assert.True(still.Hud);
    }

    // [EDGE-copy-logs-settings-42] Dalamud stops a plugin's drawing while the HUD is hidden: there is nothing to wait on it with.
    [Fact]
    public void The_wait_runs_on_framework_updates()
    {
        Assert.DoesNotContain(typeof(IScreenshotGame).GetMembers(), m => m.Name.Contains("Draw") && m.Name is not ("DrawnFrames" or "get_DrawnFrames"));
        Assert.DoesNotContain("UiBuilder.Draw", SourceText.Read("Proteus/Interop/ScreenshotGame.cs"));
        Assert.DoesNotContain("ui.Draw", SourceText.Read("Proteus/Interop/ScreenshotGame.cs"));
        var game = new Fake();
        Assert.NotNull(game.Drive(On(game).TakeAsync()).Png);
    }

    // [EDGE-copy-logs-settings-43]
    [Fact]
    public void Dispose_off_the_framework_thread_is_bounded()
    {
        var game = new Fake();
        var shooter = On(game);
        var idle = Stopwatch.StartNew();
        On(game).Dispose();
        Assert.True(idle.ElapsedMilliseconds < 400, "waited with no capture running");

        var shot = shooter.TakeAsync();
        game.StepUntil(() => game.EverHid);
        var waited = Stopwatch.StartNew();
        shooter.Dispose();   // no update ever runs its queue
        Assert.InRange(waited.ElapsedMilliseconds, 300, 10_000);
        game.Drive(shot);    // and the put-back it queued still runs when one does
        Assert.True(game.Hud);
    }

    // [EDGE-copy-logs-settings-45]
    [Fact]
    public void The_HUD_is_back_before_the_readback()
    {
        var game = new Fake();
        game.Taken.OnRead = () => new TaskCompletionSource().Task;
        var (png, why) = game.Drive(On(game, read: Short).TakeAsync());
        Assert.Null(png);
        Assert.NotNull(why);
        Assert.Contains($"read {GameScreenshot.MaxSide}, HUD back", game.Calls);
        // [AC-copy-logs-settings-8] The screenshot never holds the export up by more than 4 seconds.
        Assert.Equal(TimeSpan.FromSeconds(4), GameScreenshot.HiddenLimit + GameScreenshot.ReadLimit);
        Assert.Equal(TimeSpan.FromSeconds(1), GameScreenshot.HiddenLimit);
    }
}
