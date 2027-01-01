using System;
using System.Threading;
using System.Threading.Tasks;

namespace Proteus.Services;

/// <summary>A frame taken on the GPU, still to be read back.</summary>
internal interface ICapturedFrame : IDisposable
{
    /// <param name="maxSide">Scale it down so its longer side is at most this; null reads it as it is.</param>
    Task<RawFrame> Read(int? maxSide, CancellationToken ct);
}

/// <summary>What <see cref="GameScreenshot"/> needs of the game (live: <c>Interop/ScreenshotGame.cs</c>).</summary>
internal interface IScreenshotGame
{
    bool OnFrameworkThread { get; }

    /// <summary>Run on the framework thread: now when already on it, else at its next update.</summary>
    Task<T> Run<T>(Func<T> f);

    /// <summary>Run on the framework thread one update later. Never tied to a plugin's draw, which Dalamud stops while the
    /// HUD is hidden.</summary>
    Task<T> NextUpdate<T>(Func<T> f);

    /// <summary>Why no picture may be taken now, or null. Framework thread.</summary>
    string? NotNow();

    /// <summary>The game's own HUD switch: chat, name plates, party list, everything. Framework thread.</summary>
    bool HudVisible { get; set; }

    /// <summary>A count that moves on once for each frame the game really draws. Framework thread.</summary>
    int DrawnFrames { get; }

    /// <summary>Take the next drawn frame, before Dalamud draws anything.</summary>
    Task<ICapturedFrame> Take(CancellationToken ct);
}

/// <summary>
/// Copy Logs' picture of the game. The exported zip is posted publicly and a picture can't be scrubbed, so it must hold no
/// name: the game's HUD is hidden for the few frames it takes, and Dalamud's windows are never in it. <b>If the HUD does not
/// read hidden the whole time, there is no picture.</b>
/// <para>
/// The HUD always comes back, and only if it was this class that hid it: after the frame is taken, in a <c>finally</c>
/// around the gate (<see cref="CaptureGate"/> abandons a capture that never completes, so a <c>finally</c> inside it might
/// never run), and on <see cref="Dispose"/>. A hide that arrives after the time is up, or after the dispose, does nothing.
/// </para>
/// </summary>
internal sealed class GameScreenshot : IDisposable
{
    /// <summary>The picture's longer side: readable, and small enough to post.</summary>
    internal const int MaxSide = 1920;

    /// <summary>Framework updates, and frames really drawn, between hiding the HUD and taking the frame: an update can pass
    /// with nothing drawn, and the frame taken would then be an old one with the HUD in it.</summary>
    internal const int WaitUpdates = 5, WaitFrames = 3;

    /// <summary>How long the HUD may be hidden, and how long reading the frame back may then take.</summary>
    internal static readonly TimeSpan HiddenLimit = TimeSpan.FromSeconds(1), ReadLimit = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan DisposeWait = TimeSpan.FromMilliseconds(500);

    private const string HudStayed = "the game's HUD could not be hidden";

    private readonly IScreenshotGame game;
    private readonly CaptureGate hiddenGate, readGate;
    private volatile bool disposed;
    private volatile bool running;  // the HUD may be hidden now or about to be
    private volatile bool hidden;   // this class hid the HUD and has not put it back; written on the framework thread

    private int firstFrame;         // drawn frames when the HUD was hidden

    public GameScreenshot(IScreenshotGame game) : this(game, HiddenLimit, ReadLimit) { }

    internal GameScreenshot(IScreenshotGame game, TimeSpan hiddenLimit, TimeSpan readLimit)
    {
        this.game = game;
        hiddenGate = new CaptureGate(hiddenLimit);
        readGate = new CaptureGate(readLimit);
    }

    /// <summary>The PNG, or why there is none (a fixed phrase, never an exception's message: it may hold a path). Never
    /// throws, and never takes longer than the two limits.</summary>
    public async Task<(byte[]? Png, string? Why)> TakeAsync()
    {
        try
        {
            ICapturedFrame frame;
            running = true;
            try { frame = await hiddenGate.Run(TakeHidden, late => late.Dispose()).ConfigureAwait(false); }
            finally { PutBackLater(); }

            // The frame is disposed by whoever reads it, a read abandoned at its limit included.
            var png = await readGate.Run(async ct =>
            {
                using (frame) return FramePng.Encode(await frame.Read(MaxSide, ct).ConfigureAwait(false));
            }).ConfigureAwait(false);
            return (png, null);
        }
        catch (NoPictureException e) { return (null, e.Message); }
        catch (CaptureTimeoutException) { return (null, "the game was drawing too slowly, or not at all"); }
        catch (CaptureBusyException) { return (null, "another one was being taken"); }
        catch (BadFrameException) { return (null, "the frame came back unreadable"); }
        catch (Exception e) { return (null, $"it failed ({e.GetType().Name})"); }
    }

    /// <summary>One of this class's own fixed reasons.</summary>
    private sealed class NoPictureException(string why) : Exception(why);

    private async Task<ICapturedFrame> TakeHidden(CancellationToken ct)
    {
        if (await game.Run(() => Hide(ct)).ConfigureAwait(false) is { } why) throw new NoPictureException(why);
        for (int updates = 1, frames = 0; updates <= WaitUpdates || frames < WaitFrames; updates++)
        {
            (bool stop, frames) = await game.NextUpdate(
                () => (ct.IsCancellationRequested || disposed || game.HudVisible, game.DrawnFrames - firstFrame)).ConfigureAwait(false);
            if (stop) throw new NoPictureException(HudStayed);
        }

        var frame = await game.Take(ct).ConfigureAwait(false);
        try
        {
            // Read before the HUD comes back: had anything shown it meanwhile, or a cutscene or logout begun, the frame may
            // hold names.
            var spoiled = await game.Run(() =>
            {
                var why = game.HudVisible ? HudStayed : game.NotNow();
                PutBack();
                return why;
            }).ConfigureAwait(false);
            return spoiled != null ? throw new NoPictureException(spoiled) : frame;
        }
        catch { frame.Dispose(); throw; }
    }

    // Framework thread. Null when the HUD now reads hidden, else why there is no picture.
    private string? Hide(CancellationToken ct)
    {
        // Again, as an earlier capture's late put-back may have cleared it; before the disposed check, as Dispose reads the
        // two the other way round.
        running = true;
        Interlocked.MemoryBarrier();
        if (disposed) return "Proteus was unloading";
        if (ct.IsCancellationRequested) return "the game was too busy";
        if (game.NotNow() is { } why) return why;
        firstFrame = game.DrawnFrames;
        if (game.HudVisible)
        {
            hidden = true;   // first: a setter that throws half way is still put back
            game.HudVisible = false;
        }
        return game.HudVisible ? HudStayed : null;
    }

    // Framework thread. Only what this class hid, and only while it is still hidden.
    private bool PutBack()
    {
        running = false;
        if (!hidden) return false;
        if (!game.HudVisible) game.HudVisible = true;
        hidden = false;   // last: should the setter throw, the next put-back tries again
        return true;
    }

    // Queued and not waited for: a hide still queued ahead of it sees its token cancelled and does nothing.
    private void PutBackLater()
    {
        try { _ = game.Run(PutBack).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); }
        catch (Exception) { /* the framework is gone, and the game with it */ }
    }

    /// <summary>Put the HUD back now; a hide still queued will do nothing.</summary>
    public void Dispose()
    {
        disposed = true;
        Interlocked.MemoryBarrier();
        // Nothing to wait for (on game exit the framework may no longer tick). Not "hidden": a hide may be running now.
        if (!running && !hidden) return;
        try
        {
            if (game.OnFrameworkThread) PutBack();
            else game.Run(PutBack).Wait(DisposeWait);
        }
        catch (Exception) { /* tearing down: the player's own HUD key brings it back */ }
    }

    /// <summary>The size that fits <paramref name="max"/> on its longer side with the shape kept; never larger.</summary>
    internal static (int Width, int Height) Fit(int width, int height, int max)
    {
        int longer = Math.Max(width, height);
        if (longer <= max) return (width, height);
        double scale = (double)max / longer;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}
