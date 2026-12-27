using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Proteus.Interop;

namespace Proteus.Services.ActorHost;

/// <summary>
/// Experimental auto-manager behind the "Actor publish (experimental)" switch in Modules (experimental). When the switch is
/// ON it periodically discovers eligible actors and lets <see cref="ActorHostPublisher"/> publish/watch them. Safety scope
/// for this phase: never the local player (index 0) and never an actor whose current original collection is the local
/// player's collection (YAB) — that collection is read by the old local second-skin path, which would also put the
/// overlay on Joel. Turning the switch OFF, disabling the plugin or unloading calls End() and rolls back everything.
/// The switch preference is remembered in Proteus's own config (default OFF) across plugin reloads; turning the switch
/// OFF saves false, while turning the in-plugin master switch off / unloading Proteus keeps the preference for next time.
/// </summary>
public sealed class ActorHostAutoManager : IDisposable
{
    private const int MaxTracked = 8;
    private const int ScanIntervalMs = 1500;
    private const int RetryNotGoMs = 5000;

    private readonly IObjectTable objects;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly GearBindingService gearBindings;
    private readonly ActorHostPreflight preflight;
    private readonly ActorHostPublisher publisher;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly Dictionary<int, long> nextAttempt = new();
    private bool wasEnabled;
    private long nextScan;
    private long nextCleanupAttempt;

    public ActorHostAutoManager(IObjectTable objects, PenumbraBridge penumbra, GlamourerBridge glamourer,
                                GearBindingService gearBindings, ActorHostPreflight preflight, ActorHostPublisher publisher,
                                Configuration config, IPluginLog log)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.gearBindings = gearBindings;
        this.preflight = preflight;
        this.publisher = publisher;
        this.config = config;
        this.log = log;
    }

    public bool Enabled => config.PluginEnabled && config.ActorHostAutoPublish;

    /// <summary>Called every frame from DrawUi (main thread); cheap when disabled or between scans.</summary>
    public void Tick(bool scanAllowed = true)
    {
        if (!Enabled)
        {
            if (wasEnabled || publisher.TrackedCount > 0 || publisher.IsActive)
            {
                var nowOff = Environment.TickCount64;
                if (nowOff < nextCleanupAttempt) return;
                nextCleanupAttempt = nowOff + 1000;
                nextAttempt.Clear();
                var lines = publisher.End();
                foreach (var l in lines) log.Information("[Proteus] {0}", l);
                if (publisher.TrackedCount == 0 && !publisher.IsActive)
                {
                    wasEnabled = false;
                    log.Information("[Proteus] actorpublish: AUTO OFF — all actor publishes/watches rolled back");
                }
                else
                {
                    log.Warning("[Proteus] actorpublish: AUTO OFF — cleanup incomplete (tracked={0}); will retry", publisher.TrackedCount);
                }
            }
            return;
        }

        if (!scanAllowed) return;

        if (!wasEnabled)
        {
            wasEnabled = true;
            nextScan = 0;
            log.Information("[Proteus] actorpublish: AUTO ON (non-local only; local player and player-collection actors excluded)");
        }

        var now = Environment.TickCount64;
        if (now < nextScan) return;
        nextScan = now + ScanIntervalMs;

        var local = penumbra.GetCollectionForObject(0);
        if (local is not { ObjectValid: true, Id: var playerCollId } || playerCollId == Guid.Empty)
        {
            log.Warning("[Proteus] actorpublish: auto-manager paused — cannot verify the local player's current collection");
            return;
        }

        for (int i = 1; i < objects.Length; i++)
        {
            if (publisher.TrackedCount >= MaxTracked) break;
            if (publisher.IsTracked(i)) continue;
            if (nextAttempt.TryGetValue(i, out var retryAt) && now < retryAt) continue;
            if (objects[i] is not ICharacter character || !character.IsValid()) continue;

            // Cheap prefilter: only actors whose worn gear matches a binding can be positive targets.
            var worn = ReadWorn(i);
            if (worn.Count == 0) continue;
            if (ActorScopeProbe.MatchingModDirectories(worn, gearBindings.Bindings).Count == 0) continue;

            // Never auto-publish in the player's current collection (YAB): the old local path reads that collection and
            // would also put the overlay on Joel. Local index 0 is excluded by the loop start.
            var coll = penumbra.GetCollectionForObject(i);
            if (coll is not { ObjectValid: true, Id: var collId } || collId == Guid.Empty || collId == playerCollId)
                continue;

            var lines = publisher.Begin(i);
            if (publisher.IsActorActive(i))
            {
                nextAttempt.Remove(i);
                foreach (var l in lines) log.Information("[Proteus] {0}", l);
            }
            else
            {
                nextAttempt[i] = now + RetryNotGoMs;
            }
        }
    }

    private IReadOnlyDictionary<string, ulong> ReadWorn(int actorIndex)
    {
        try
        {
            var state = glamourer.GetObjectState(actorIndex);
            if (state == null) return new Dictionary<string, ulong>();
            return GearBindingPlanner.ReadWorn(state, Array.Empty<string>(), Array.Empty<ulong>(), null);
        }
        catch { return new Dictionary<string, ulong>(); }
    }

    public void Dispose()
    {
        if (!wasEnabled) return;
        wasEnabled = false;
        try
        {
            var lines = publisher.End();
            foreach (var l in lines) log.Information("[Proteus] {0}", l);
            log.Information("[Proteus] actorpublish: AUTO OFF (dispose) — actor publishes/watches rolled back");
        }
        catch (Exception ex) { log.Error(ex, "[Proteus] actorpublish auto-manager dispose cleanup failed"); }
    }
}
