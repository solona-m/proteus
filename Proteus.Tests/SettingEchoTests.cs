using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using Settings = Proteus.Interop.PenumbraBridge.ModSettingsSnapshot;

namespace Proteus.Tests;

/// <summary>#198: a temporary setting changed right after a Proteus redraw is acted on once the echo window closes; the
/// same setting written again is not.</summary>
public class SettingEchoTests
{
    private static readonly Guid Coll = Guid.NewGuid();
    private const string Mod = "Stockings";

    private static Settings S(bool on = true, int priority = 0, params (string Group, string[] Options)[] chosen)
        => new(on, priority, chosen.ToDictionary(c => c.Group, c => c.Options.ToList()), false, true);

    private sealed class Port : SettingRechecks.IPort
    {
        public long Now { get; set; } = 1000;
        public long WindowEnds { get; set; } = 1500;
        public bool Alive { get; set; } = true;
        public Guid? PlayerCollection { get; set; } = Coll;
        public Settings? Live;
        public bool Unreadable;
        public int Reads;
        public readonly List<(string Mod, bool Own)> Acts = [];
        private readonly List<(long At, Action Run)> timers = [];

        public bool TryRead(Guid collection, string modDir, out Settings? settings)
        {
            Reads++;
            settings = Live;
            return !Unreadable;
        }

        public void After(long delayMs, Action action) => timers.Add((Now + delayMs, action));
        public void Act(Guid collection, string modDir, bool own) => Acts.Add((modDir, own));

        /// <summary>Run the next timer at its time; false when none is waiting.</summary>
        public bool Step(Action? before = null)
        {
            if (timers.Count == 0) return false;
            var next = timers.MinBy(t => t.At);
            timers.Remove(next);
            Now = Math.Max(Now, next.At);
            before?.Invoke();
            next.Run();
            return true;
        }

        public void RunAll() { while (Step()) { } }
    }

    private static (SettingEchoMemory Memory, Port Port, SettingRechecks Rechecks) New(Settings? composited)
    {
        var memory = new SettingEchoMemory();
        memory.Seed([(Coll, Mod, composited)]);
        var port = new Port { Live = composited };
        return (memory, port, new SettingRechecks(memory, port));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-6")]
    public void ChangedInWindow_ActedOnOnce_AfterItCloses()
    {
        // [AC-issue-sweep-e-6]
        var (_, port, rechecks) = New(S(chosen: ("Colour", ["Black"])));
        port.Live = S(chosen: ("Colour", ["Red"]));
        rechecks.Schedule(Coll, Mod, own: false);
        Assert.Empty(port.Acts);
        port.RunAll();
        Assert.Equal([(Mod, false)], port.Acts);
        Assert.True(port.Now >= port.WindowEnds);
        // Noted: Glamourer writing it again after the redraw that follows is an echo.
        rechecks.Schedule(Coll, Mod, own: false);
        port.RunAll();
        Assert.Single(port.Acts);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-9")]
    public void Coalesced()
    {
        // [EDGE-issue-sweep-e-9] Several echoes: one look, nothing done, nothing left waiting.
        var (_, port, rechecks) = New(S());
        for (int i = 0; i < 5; i++) rechecks.Schedule(Coll, i % 2 == 0 ? Mod : Mod.ToUpperInvariant(), own: false);
        port.RunAll();
        Assert.Equal(1, port.Reads);
        Assert.Empty(port.Acts);
        Assert.False(port.Step());
    }

    [Theory]
    [Trait("Plan", "EDGE-issue-sweep-e-10")]
    [InlineData(true)]
    [InlineData(false)]
    public void Disposed_Nothing(bool otherCollection)
    {
        // [EDGE-issue-sweep-e-10] Disposed, switched off, or the player on another collection by then.
        var (_, port, rechecks) = New(S());
        port.Live = S(on: false);
        rechecks.Schedule(Coll, Mod, own: false);
        if (otherCollection) port.PlayerCollection = Guid.NewGuid();
        else port.Alive = false;
        port.RunAll();
        Assert.Equal(0, port.Reads);
        Assert.Empty(port.Acts);
    }

    [Theory]
    [Trait("Plan", "EDGE-issue-sweep-e-11")]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void OwnChange_StaysHeld(bool first, bool second, bool held)
    {
        // [EDGE-issue-sweep-e-11] Held with the auto refit's batch only when nothing but its own writes came.
        var (_, port, rechecks) = New(S());
        port.Live = S(on: false);
        rechecks.Schedule(Coll, Mod, first);
        rechecks.Schedule(Coll, Mod, second);
        port.RunAll();
        Assert.Equal([(Mod, held)], port.Acts);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-27")]
    public void FirstEchoAfterComposite_Nothing()
    {
        // [EDGE-issue-sweep-e-27] The composite's own read is the memory, the first after a load included.
        var (_, port, rechecks) = New(S(priority: 3, chosen: ("Lace", ["A", "B"])));
        port.Live = S(priority: 3, chosen: [("Lace", ["B", "A"]), ("Unused", [])]);
        rechecks.Schedule(Coll, Mod, own: false);
        port.RunAll();
        Assert.Empty(port.Acts);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-28")]
    public void SuppressedWrite_ThenComposite_EchoIsNothing()
    {
        // [EDGE-issue-sweep-e-28] Written with no event seen; the composite that follows reads it, and its echo is one.
        var (memory, port, rechecks) = New(S());
        port.Live = S(on: false);
        memory.Seed([(Coll, Mod, port.Live)]);
        rechecks.Schedule(Coll, Mod, own: false);
        port.RunAll();
        Assert.Empty(port.Acts);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-29")]
    public void RedrawAgain_ReArms_Bounded()
    {
        // [EDGE-issue-sweep-e-29] A redraw before each look moves it on, four times; then it is judged all the same.
        var (_, port, rechecks) = New(S());
        port.Live = S(on: false);
        rechecks.Schedule(Coll, Mod, own: false);
        for (int i = 0; i < SettingRechecks.MaxRearms; i++)
        {
            Assert.True(port.Step(() => port.WindowEnds = port.Now + 1500));
            Assert.Empty(port.Acts);
        }
        Assert.True(port.Step(() => port.WindowEnds = port.Now + 1500));
        Assert.Single(port.Acts);
        Assert.False(port.Step());
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-6")]
    public void Unset_IsAnAnswer_UnreadableIsNot()
    {
        // [AC-issue-sweep-e-6] The temporary setting taken off a mod the collection never configured is a change.
        var (_, port, rechecks) = New(S());
        port.Unreadable = true;
        rechecks.Schedule(Coll, Mod, own: false);
        port.RunAll();
        Assert.Empty(port.Acts);
        (port.Unreadable, port.Live) = (false, null);
        rechecks.Schedule(Coll, Mod, own: false);
        port.RunAll();
        Assert.Single(port.Acts);
    }
}
