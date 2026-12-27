using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Proteus.Interop;

namespace Proteus.Services.ActorHost;

/// <summary>
/// M6 unified auto-manager behind the single "All-scene character binding optimization" switch in Modules (experimental).
/// When the switch is ON it first suppresses the old local second-skin pipeline through
/// <see cref="CompositorService.BeginActorHostSuppression"/> (which also gates the old local gear/design binding),
/// waits until its output/carriers are actually withdrawn, and then publishes every eligible actor — non-local actors,
/// the local player index 0 and actors in the player's current collection — through the actor-host pipeline.
/// While it owns the local player the old local path and bindings are quiet; turning the switch OFF rolls actor-host
/// back first and only then restores the old local path/bindings.
///
/// Release is strictly ordered: every actor-host session is rolled back first (TrackedCount==0), and only then is the old
/// local pipeline re-enabled. If rollback is incomplete the old path stays suppressed (fail-closed) and is retried.
/// Turning the auto switch OFF, disabling the plugin or unloading rolls back everything. Switch preferences are
/// remembered in Proteus's own config (default OFF).
/// </summary>
public sealed class ActorHostAutoManager : IDisposable
{
    private const int MaxTracked = 8;
    private const int ScanIntervalMs = 1500;
    private const int RetryNotGoMs = 5000;
    private const int RetryLocalNotGoMs = 1500;

    private readonly IObjectTable objects;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly GearBindingService gearBindings;
    private readonly ActorHostPreflight preflight;
    private readonly ActorHostPublisher publisher;
    private readonly CompositorService compositor;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly Dictionary<int, long> nextAttempt = new();
    private bool wasEnabled;
    private bool localSuppressionOwned;
    private bool suppressionWaitLogged;
    private long nextScan;
    private long nextCleanupAttempt;

    public ActorHostAutoManager(IObjectTable objects, PenumbraBridge penumbra, GlamourerBridge glamourer,
                                GearBindingService gearBindings, ActorHostPreflight preflight, ActorHostPublisher publisher,
                                CompositorService compositor, Configuration config, IPluginLog log)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.gearBindings = gearBindings;
        this.preflight = preflight;
        this.publisher = publisher;
        this.compositor = compositor;
        this.config = config;
        this.log = log;
    }

    public bool Enabled => config.PluginEnabled && config.ActorHostAutoPublish;

    /// <summary>Unified switch: local takeover is always part of the single ON state.</summary>
    public bool TakeOverLocal => Enabled;

    /// <summary>Called every frame from DrawUi (main thread); cheap when disabled or between scans.</summary>
    public void Tick(bool scanAllowed = true)
    {
        var now = Environment.TickCount64;
        var autoEnabled = config.PluginEnabled && config.ActorHostAutoPublish;
        var wantLocal = autoEnabled;

        if (!autoEnabled)
        {
            // Settle redraws scheduled by a rollback must still run when the master switch is OFF (AutoRefreshTick is
            // skipped then). This poll is cheap (dictionary empty most ticks).
            foreach (var l in publisher.TickDeferredRedraws()) log.Information("[Proteus] {0}", l);
            if (wasEnabled || localSuppressionOwned || publisher.TrackedCount > 0 || publisher.IsActive || publisher.LocalTakeoverActive)
            {
                var nowOff = Environment.TickCount64;
                if (nowOff < nextCleanupAttempt) return;
                nextCleanupAttempt = nowOff + 1000;
                nextAttempt.Clear();
                var lines = publisher.End();
                foreach (var l in lines) log.Information("[Proteus] {0}", l);
                if (publisher.TrackedCount == 0 && !publisher.IsActive)
                {
                    if (localSuppressionOwned)
                    {
                        if (!compositor.ReleaseActorHostSuppression(reenableOldPipeline: config.PluginEnabled))
                        {
                            log.Warning("[Proteus] actorpublish: AUTO OFF — waiting for local takeover cleanup before releasing the old path; will retry");
                            return;
                        }
                        localSuppressionOwned = false;
                        suppressionWaitLogged = false;
                        log.Information("[Proteus] actorpublish: local takeover released");
                    }
                    if (publisher.LocalTakeoverActive) publisher.SetLocalTakeoverActive(false);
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

        if (wantLocal)
        {
            if (!localSuppressionOwned)
            {
                localSuppressionOwned = true;   // acquiring/owning suppression; release must still be ordered after rollback
                suppressionWaitLogged = false;
            }
            if (!compositor.ActorHostSuppressReady)
            {
                if (!compositor.BeginActorHostSuppression())
                {
                    if (!suppressionWaitLogged)
                    {
                        suppressionWaitLogged = true;
                        if (compositor.ActorHostSuppressError is { } err)
                            log.Warning("[Proteus] actorpublish: unified local suppression failed (fail-closed; retrying, no actor-host publish until resolved): {0}", err);
                        else
                            log.Information("[Proteus] actorpublish: unified local takeover requested — suppressing old local second-skin...");
                    }
                    return;
                }
                suppressionWaitLogged = false;
                log.Information("[Proteus] actorpublish: unified local takeover active — old local second-skin suppressed");
            }
            if (!publisher.LocalTakeoverActive)
            {
                publisher.SetLocalTakeoverActive(true);
                // Suppression just became ready: rescan immediately so index 0 and player-collection actors are picked up.
                nextScan = 0;
                nextAttempt.Clear();
                log.Information("[Proteus] actorpublish: local takeover ready — scanning index 0 and player-collection actors");
            }
        }
        if (!wasEnabled)
        {
            wasEnabled = true;
            nextScan = 0;
            log.Information("[Proteus] actorpublish: AUTO ON (all-scene binding optimization; eligible actors include non-local, index 0 and the player's current collection)");
        }

        if (publisher.LoadingCount > 0) return;   // one background compose at a time; slow is fine, smooth frames matter
        if (now < nextScan) return;
        nextScan = now + ScanIntervalMs;

        Guid? playerCollId = null;
        if (!wantLocal)
        {
            var local = penumbra.GetCollectionForObject(0);
            if (local is not { ObjectValid: true, Id: var pid } || pid == Guid.Empty)
            {
                log.Warning("[Proteus] actorpublish: auto-manager paused — cannot verify the local player's current collection");
                return;
            }
            playerCollId = pid;
        }

        var firstIndex = wantLocal ? 0 : 1;
        for (int i = firstIndex; i < objects.Length; i++)
        {
            if (publisher.TrackedCount >= MaxTracked) break;
            if (publisher.IsTracked(i)) continue;
            if (nextAttempt.TryGetValue(i, out var retryAt) && now < retryAt) continue;
            if (objects[i] is not ICharacter character || !character.IsValid()) continue;

            // Cheap prefilter: only actors whose worn gear matches a binding can be positive targets.
            var worn = ReadWorn(i);
            if (worn.Count == 0) continue;
            if (ActorScopeProbe.MatchingModDirectories(worn, gearBindings.Bindings).Count == 0) continue;

            if (!wantLocal)
            {
                // M5 behaviour: never auto-publish in the player's current collection while the old local path is active.
                var coll = penumbra.GetCollectionForObject(i);
                if (coll is not { ObjectValid: true, Id: var collId } || collId == Guid.Empty || collId == playerCollId)
                    continue;
            }
            // P2: old path is suppressed and ready; index 0 and player-collection actors are allowed through actor-host.

            if (publisher.QueueBegin(i))
            {
                nextAttempt.Remove(i);
                log.Information("[Proteus] actorpublish: actor #{0} queued for background compose (UI stays responsive; publish follows on a later frame)", i);
                break;   // start at most one new load per scan; the next actor is picked up on a later scan
            }
            nextAttempt[i] = now + (i == 0 ? RetryLocalNotGoMs : RetryNotGoMs);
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
        try
        {
            var lines = publisher.End();
            foreach (var l in lines) log.Information("[Proteus] {0}", l);
            if (publisher.TrackedCount == 0 && !publisher.IsActive)
            {
                if (localSuppressionOwned)
                {
                    if (compositor.ReleaseActorHostSuppression(reenableOldPipeline: false))
                    {
                        localSuppressionOwned = false;
                        publisher.SetLocalTakeoverActive(false);
                    }
                    else log.Warning("[Proteus] actorpublish: AUTO OFF (dispose) — local takeover cleanup still running; old path stays suppressed");
                }
                else if (publisher.LocalTakeoverActive) publisher.SetLocalTakeoverActive(false);
                if (wasEnabled || publisher.TrackedCount > 0 || publisher.IsActive)
                    log.Information("[Proteus] actorpublish: AUTO OFF (dispose) — actor publishes/watches rolled back");
                wasEnabled = false;
            }
            else
            {
                log.Warning("[Proteus] actorpublish: AUTO OFF (dispose) — rollback incomplete (tracked={0}); old path stays suppressed (fail-closed)", publisher.TrackedCount);
            }
        }
        catch (Exception ex) { log.Error(ex, "[Proteus] actorpublish auto-manager dispose cleanup failed"); }
    }
}
