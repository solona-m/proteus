using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Proteus.Interop;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="DrawnCollectionWatch"/>: when it asks Penumbra which collection it drew the player with, what it publishes,
/// and what it logs. Driven tick by tick with fakes for both of Penumbra's answers.
/// </summary>
public class DrawnCollectionWatchTests
{
    private const nint A = 0x1000, B = 0x5000, D1 = 0x2000, D2 = 0x2100, Other = 0x9000;
    private static readonly Guid X = Guid.NewGuid(), Y = Guid.NewGuid(), Def = Guid.NewGuid();

    private sealed class Fake
    {
        public bool OnFramework = true;
        public bool? P4Valid = false;            // null: the call fails
        public bool Individual;
        public Func<nint, (nint, (Guid, string))> Drawn = d => (A, (X, "SecretColl"));
        public int P4Calls, DrawnCalls;
        public readonly List<nint> DrawnArgs = [];
        public readonly List<string> Lines = [];
        public readonly DrawnCollectionWatch Watch;

        public Fake()
        {
            Watch = new DrawnCollectionWatch(
                () => OnFramework,
                () => { P4Calls++; return P4Valid is { } v ? (v, Individual, (Def, "Default")) : null; },
                d => { DrawnCalls++; DrawnArgs.Add(d); return Drawn(d); },
                Lines.Add);
        }

        public bool Tick(long t, nint player = A, nint draw = D1, bool name = true) => Watch.Tick(t, player, draw, name);
    }

    /// <summary>Two counted invalid checks a refresh apart: the player is confirmed and answered for at t=1000.</summary>
    private static Fake Confirmed(Func<nint, (nint, (Guid, string))>? drawn = null)
    {
        var f = new Fake();
        if (drawn != null) f.Drawn = drawn;
        f.Tick(0);
        f.Tick(1000);
        return f;
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-1")]
    public void Confirmed_rejected_player_publishes_penumbras_drawn_collection()   // [AC-cn-player-collection-1]
    {
        var f = new Fake();
        Assert.False(f.Tick(0));
        Assert.Null(f.Watch.Published);
        Assert.Equal(0, f.DrawnCalls);
        Assert.True(f.Tick(1000));
        Assert.Equal(X, f.Watch.Published!.Id);
        Assert.Equal([D1], f.DrawnArgs);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-3")]
    public void Valid_p4_never_asks_the_drawn_gate_and_logs_nothing()   // [AC-cn-player-collection-3]
    {
        var f = new Fake { P4Valid = true };
        for (long t = 0; t < 20_000; t += 100)
            Assert.False(f.Tick(t, draw: t % 3000 == 0 ? D2 : D1));
        Assert.Equal(0, f.DrawnCalls);
        Assert.Empty(f.Lines);
        Assert.Null(f.Watch.Published);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-3")]
    [Trait("Plan", "EDGE-cn-player-collection-21")]
    public void Latin_player_briefly_invalid_at_login_publishes_nothing()   // [AC-cn-player-collection-3] [EDGE-cn-player-collection-21]
    {
        var f = new Fake();
        Assert.False(f.Tick(0));        // invalid once
        f.P4Valid = true;
        Assert.False(f.Tick(1000));     // then valid: sticky
        f.P4Valid = false;
        Assert.False(f.Tick(5000));
        Assert.False(f.Tick(6000));
        Assert.False(f.Tick(7000, draw: D2));
        Assert.Equal(0, f.DrawnCalls);
        Assert.Null(f.Watch.Published);
        Assert.Empty(f.Lines);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-3")]
    [Trait("Plan", "EDGE-cn-player-collection-24")]
    public void Empty_name_checks_never_count()   // [AC-cn-player-collection-3] [EDGE-cn-player-collection-24]
    {
        var f = new Fake();
        Assert.False(f.Tick(0, name: false));
        Assert.False(f.Tick(1000, name: false));
        Assert.Equal(0, f.P4Calls);
        Assert.Equal(0, f.DrawnCalls);
        f.P4Valid = true;
        Assert.False(f.Tick(2000));     // the name arrives; Penumbra identifies the player
        f.P4Valid = false;
        Assert.False(f.Tick(3000));
        Assert.False(f.Tick(4000));
        Assert.Equal(0, f.DrawnCalls);
        Assert.Null(f.Watch.Published);
        Assert.Empty(f.Lines);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-4")]
    public void No_player_asks_nothing_and_publishes_null()   // [AC-cn-player-collection-4]
    {
        var f = new Fake();
        for (long t = 0; t < 5000; t += 500) Assert.False(f.Tick(t, player: 0, draw: 0, name: false));
        Assert.Equal(0, f.P4Calls);
        Assert.Equal(0, f.DrawnCalls);
        Assert.Null(f.Watch.Published);
        Assert.Empty(f.Lines);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-6")]
    public void Diagnostic_logs_once_per_key_change()   // [AC-cn-player-collection-6]
    {
        var f = Confirmed(_ => (Other, (X, "x")));   // mismatch from the start
        for (long t = 2000; t <= 11_000; t += 1000) f.Tick(t);
        Assert.Equal(
            ["[Proteus] player collection: Penumbra did not identify the player (individual=no); drawn collection: answer=game-object-mismatch published=no"],
            f.Lines);
        f.Drawn = _ => (A, (X, "x"));
        f.Tick(12_000);
        Assert.Equal(2, f.Lines.Count);
        Assert.Equal("[Proteus] player collection: Penumbra did not identify the player (individual=no); drawn collection: answer=ok published=yes",
                     f.Lines[1]);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-1")]
    public void Answer_for_another_object_is_not_published()   // [EDGE-cn-player-collection-1]
    {
        var f = Confirmed(_ => (Other, (X, "x")));
        Assert.Null(f.Watch.Published);
        Assert.Contains("answer=game-object-mismatch", Assert.Single(f.Lines));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-1")]
    public void Mismatch_after_publish_needs_two_refreshes()   // [EDGE-cn-player-collection-1]
    {
        var f = Confirmed();
        Assert.Equal(X, f.Watch.Published!.Id);
        f.Drawn = _ => (Other, (Y, "y"));
        Assert.False(f.Tick(2000));
        Assert.Equal(X, f.Watch.Published!.Id);   // once: kept
        Assert.False(f.Tick(3000));
        Assert.Null(f.Watch.Published);           // twice: dropped
        Assert.Contains("answer=game-object-mismatch published=no", f.Lines[^1]);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-1")]
    [Trait("Plan", "AC-cn-player-collection-6")]
    public void Two_redraws_inside_a_refresh_keep_the_answer()   // [EDGE-cn-player-collection-1] [AC-cn-player-collection-6]
    {
        var f = Confirmed();
        int lines = f.Lines.Count;
        f.Drawn = _ => (Other, (Y, "y"));              // each new draw object unknown to Penumbra at first
        Assert.False(f.Tick(1500, draw: D2));
        Assert.False(f.Tick(1600, draw: 0x2200));      // a second redraw 100 ms later
        Assert.Equal(X, f.Watch.Published!.Id);        // not a refresh apart yet: kept
        f.Drawn = _ => (A, (X, "x"));
        Assert.False(f.Tick(2600));                    // known now: ok, nothing changed
        Assert.Equal(X, f.Watch.Published!.Id);
        Assert.Equal(lines, f.Lines.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-9")]
    public void P4_failure_keeps_the_last_individual_answer()   // [EDGE-cn-player-collection-9]
    {
        var f = new Fake { Individual = true };
        f.Tick(0);
        f.Tick(1000);
        f.P4Valid = null;
        f.Tick(2000);
        f.Tick(3000);
        Assert.Contains("(individual=yes); drawn collection: answer=p4-failed", f.Lines[^1]);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-2")]
    public void Empty_guid_is_never_published()   // [EDGE-cn-player-collection-2]
    {
        var f = new Fake { Drawn = _ => (A, (Guid.Empty, "None")) };
        Assert.False(f.Tick(0));
        Assert.False(f.Tick(1000));
        Assert.Null(f.Watch.Published);
        Assert.Contains("answer=empty-id", Assert.Single(f.Lines));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-3")]
    public void Throwing_gate_publishes_null_and_logs_once()   // [EDGE-cn-player-collection-3]
    {
        var f = Confirmed(_ => throw new InvalidOperationException("IPC not ready"));
        for (long t = 2000; t <= 6000; t += 1000) f.Tick(t);
        Assert.Null(f.Watch.Published);
        Assert.Contains("answer=threw", Assert.Single(f.Lines));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-4")]
    public void Draw_object_gap_keeps_the_answer()   // [EDGE-cn-player-collection-4]
    {
        var f = Confirmed();
        int calls = f.DrawnCalls, lines = f.Lines.Count;
        for (long t = 1100; t <= 3500; t += 200) Assert.False(f.Tick(t, draw: 0));
        Assert.Equal(X, f.Watch.Published!.Id);
        Assert.Equal(calls, f.DrawnCalls);
        Assert.Equal(lines, f.Lines.Count);
        f.Tick(3600, draw: D2);                    // the new draw object is asked about at once
        Assert.Equal(calls + 1, f.DrawnCalls);
        Assert.Equal(D2, f.DrawnArgs[^1]);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-5")]
    public void New_player_address_clears_and_reconfirms()   // [EDGE-cn-player-collection-5]
    {
        var f = Confirmed();
        f.Drawn = d => (B, (Y, "y"));
        Assert.False(f.Tick(1200, player: B));
        Assert.Null(f.Watch.Published);            // cleared at once, not answered before confirmation
        Assert.True(f.Tick(2200, player: B));
        Assert.Equal(Y, f.Watch.Published!.Id);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-6")]
    public void Reassignment_is_picked_up_on_refresh()   // [EDGE-cn-player-collection-6]
    {
        var f = Confirmed();
        f.Drawn = _ => (A, (Y, "y"));
        Assert.False(f.Tick(1500));
        Assert.Equal(X, f.Watch.Published!.Id);
        Assert.True(f.Tick(2000));
        Assert.Equal(Y, f.Watch.Published!.Id);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-7")]
    public void Reset_publishes_null()   // [EDGE-cn-player-collection-7]
    {
        var f = Confirmed();
        f.Watch.Reset();
        Assert.Null(f.Watch.Published);
        Assert.False(f.Tick(1100));                // confirmed afresh
        Assert.True(f.Tick(2100));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-8")]
    public void P4_turning_valid_clears_published_without_event()   // [EDGE-cn-player-collection-8]
    {
        var f = Confirmed();
        int calls = f.DrawnCalls;
        f.P4Valid = true;
        Assert.False(f.Tick(2000));
        Assert.Null(f.Watch.Published);
        f.P4Valid = false;
        for (long t = 3000; t <= 6000; t += 1000) Assert.False(f.Tick(t));
        Assert.Equal(calls, f.DrawnCalls);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-9")]
    public void P4_failure_in_watch_is_quiet_and_neither_confirms_nor_validates()   // [EDGE-cn-player-collection-9]
    {
        var f = new Fake { P4Valid = null };
        for (long t = 0; t <= 4000; t += 1000) Assert.False(f.Tick(t));
        Assert.Equal(0, f.DrawnCalls);
        Assert.Empty(f.Lines);
        f.P4Valid = false;                         // not validated: it can still be confirmed
        f.Tick(5000);
        Assert.True(f.Tick(6000));

        f.P4Valid = null;                          // once confirmed, a failure is a worse outcome
        f.Tick(7000);
        f.Tick(8000);
        Assert.Null(f.Watch.Published);
        Assert.Contains("answer=p4-failed", f.Lines[^1]);
        Assert.Single(f.Lines, l => l.Contains("p4-failed"));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-11")]
    public void Published_is_a_volatile_immutable_record()   // [EDGE-cn-player-collection-11]
    {
        var field = typeof(DrawnCollectionWatch).GetField("published", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Contains(typeof(IsVolatile), field.GetRequiredCustomModifiers());
        var t = typeof(DrawnCollectionAnswer);
        Assert.True(t.IsSealed);
        foreach (var p in t.GetProperties())
            Assert.Contains(p.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m == typeof(IsExternalInit));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-12")]
    public void No_calls_between_refreshes()   // [EDGE-cn-player-collection-12]
    {
        var f = new Fake();
        for (long t = 0; t < 1000; t += 10) f.Tick(t);
        Assert.Equal(1, f.P4Calls);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-16")]
    public void First_resolution_after_no_player_returns_changed()   // [EDGE-cn-player-collection-16]
    {
        var f = new Fake();
        for (long t = 0; t < 3000; t += 500) Assert.False(f.Tick(t, player: 0, draw: 0, name: false));
        Assert.False(f.Tick(3000));
        Assert.True(f.Tick(4000));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-17")]
    public void Diagnostic_has_no_names_or_ids()   // [EDGE-cn-player-collection-17]
    {
        var f = Confirmed();
        f.Drawn = _ => (Other, (Y, "SecretColl"));
        f.Tick(2000); f.Tick(3000);
        Assert.NotEmpty(f.Lines);
        foreach (var l in f.Lines)
        {
            Assert.DoesNotContain("SecretColl", l);
            Assert.DoesNotContain("Default", l);
            Assert.DoesNotContain(X.ToString(), l);
            Assert.DoesNotContain(Y.ToString(), l);
        }
        // Neither the watch nor a tick is ever given a name: only whether it has loaded.
        Assert.DoesNotContain(typeof(DrawnCollectionWatch).GetConstructors().Single().GetParameters(), p => p.ParameterType == typeof(string));
        Assert.DoesNotContain(typeof(DrawnCollectionWatch).GetMethod("Tick")!.GetParameters(), p => p.ParameterType == typeof(string));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-18")]
    public void Confirmation_needs_refresh_interval()   // [EDGE-cn-player-collection-18]
    {
        var f = new Fake();
        f.Tick(0);
        Assert.False(f.Tick(300, draw: D2));       // a check, but too soon to confirm
        Assert.Null(f.Watch.Published);
        Assert.True(f.Tick(1000));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-19")]
    public void Load_screen_restarts_confirmation()   // [EDGE-cn-player-collection-19]
    {
        var f = new Fake();
        f.Tick(0);
        for (long t = 500; t <= 2500; t += 500) f.Tick(t, player: 0, draw: 0, name: false);   // the load screen
        Assert.False(f.Tick(2600));                // the first counted check again
        Assert.Null(f.Watch.Published);
        Assert.Empty(f.Lines);
        Assert.True(f.Tick(3600));

        // Confirmed before a load screen: cleared during it, published again after two checks, no new line.
        int lines = f.Lines.Count;
        f.Tick(4000, player: 0, draw: 0, name: false);
        Assert.Null(f.Watch.Published);
        Assert.False(f.Tick(5000));
        Assert.True(f.Tick(6000));
        Assert.Equal(X, f.Watch.Published!.Id);
        Assert.Equal(lines, f.Lines.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-20")]
    public void Persistent_mismatch_publishes_null_and_logs_once()   // [EDGE-cn-player-collection-20]
    {
        var f = Confirmed(_ => (Other, (X, "x")));
        for (long t = 2000; t <= 30_000; t += 1000) Assert.False(f.Tick(t));
        Assert.Null(f.Watch.Published);
        Assert.Single(f.Lines);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-22")]
    public void Off_thread_tick_does_nothing()   // [EDGE-cn-player-collection-22]
    {
        var f = Confirmed();
        var before = f.Watch.Published;
        int p4 = f.P4Calls, drawn = f.DrawnCalls;
        f.OnFramework = false;
        Assert.False(f.Tick(5000, player: B, draw: D2));
        Assert.Same(before, f.Watch.Published);
        Assert.Equal(p4, f.P4Calls);
        Assert.Equal(drawn, f.DrawnCalls);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-23")]
    public void Ten_redraw_cycles_log_at_most_one_line()   // [EDGE-cn-player-collection-23]
    {
        var f = new Fake();
        bool fresh = false;
        f.Drawn = _ => fresh ? (Other, (X, "x")) : (A, (X, "x"));   // a new draw object is unknown to Penumbra at first
        int changed = 0;
        if (f.Tick(0)) changed++;
        if (f.Tick(1000)) changed++;
        long t = 1000;
        for (int cycle = 0; cycle < 10; cycle++)
        {
            for (int i = 0; i < 3; i++) if (f.Tick(t += 16, draw: 0)) changed++;
            fresh = true;
            nint draw = 0x4000 + cycle * 0x100;
            if (f.Tick(t += 16, draw: draw)) changed++;   // mismatch once: kept
            fresh = false;
            if (f.Tick(t += 1000, draw: draw)) changed++; // known now: ok
            Assert.Equal(X, f.Watch.Published!.Id);
        }
        Assert.True(f.Lines.Count <= 1, string.Join("\n", f.Lines));
        Assert.True(changed <= 1);
    }
}
