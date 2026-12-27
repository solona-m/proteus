using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Proteus.Services;

/// <summary>
/// M6/P2: temporary ownership hand-off between the old local second-skin pipeline and actor-host. While
/// <see cref="_actorHostLocalOwned"/> is set the old pipeline must not trigger, boot, publish or reconcile carriers; its
/// managed Proteus output and Glamourer carrier items are withdrawn first. Only after the withdrawal task has finished
/// (<see cref="ActorHostSuppressReady"/>) may actor-host capture/publish the local player (or actors in the player's
/// current collection). Release is called by the actor-host manager only after every actor-host session has rolled back,
/// so old and new paths never draw the player at the same time.
/// </summary>
public partial class CompositorService
{
    private volatile bool _actorHostLocalOwned;
    private volatile bool _actorHostSuppressReady;
    private volatile bool _actorHostCleanupRunning;
    private volatile string? _actorHostSuppressError;

    /// <summary>True from BeginActorHostSuppression until ReleaseActorHostSuppression.</summary>
    public bool ActorHostLocalOwned => _actorHostLocalOwned;

    /// <summary>True once the old local output/carriers have actually been withdrawn; failures stay false (fail-closed).</summary>
    public bool ActorHostSuppressReady => _actorHostSuppressReady;

    public string? ActorHostSuppressError => _actorHostSuppressError;

    /// <summary>Start (or poll) suppressing the old local pipeline. Idempotent. Returns true only when withdrawal is
    /// complete; the caller must keep polling / wait for <see cref="ActorHostSuppressReady"/> before publishing local.</summary>
    public bool BeginActorHostSuppression()
    {
        if (_disposed || !penumbra.IsAvailable) return false;
        if (_actorHostLocalOwned && _actorHostSuppressReady) return true;

        if (!_actorHostLocalOwned)
        {
            _actorHostLocalOwned = true;
            _actorHostSuppressReady = false;
            _actorHostSuppressError = null;
            _lastCompositeFingerprint = null;

            // Cancel any debounced trigger and supersede runs already in flight before withdrawing what they wrote.
            recompositeGate.Next();
            Interlocked.Increment(ref _recompositeEpoch);
        }

        if (_actorHostCleanupRunning) return false;
        ForceRemoveRecordedCarriersForActorHost();
        if (_injectedGlasses || _injectedCarrierSlots.Count > 0)
        {
            _actorHostSuppressError = "recorded old local carrier(s) could not be removed";
            log.Warning("[Proteus] actor-host local takeover: recorded old local carrier(s) still present (glasses={0}, slots=[{1}]); refusing to mark ready",
                _injectedGlasses, string.Join(",", _injectedCarrierSlots));
            return false;
        }
        _actorHostSuppressError = null;

        // Snapshot the original player collection while the local player still draws it; actor-host assigns its temp
        // collection only after this task reports ready.
        var collId = penumbra.GetPlayerCollectionId();
        _actorHostCleanupRunning = true;
        _ = Task.Run(() =>
        {
            try
            {
                // Wait for old in-flight composites to finish before withdrawing and reporting ready. They are already
                // superseded/cancelled and CommitLocators/Reconcile/Reconcile carrier writes check _actorHostLocalOwned.
                for (var i = 0; i < 250 && Volatile.Read(ref _compositesInFlight) > 0; i++)
                    Thread.Sleep(20);
                if (Volatile.Read(ref _compositesInFlight) > 0)
                {
                    _actorHostSuppressError = "an old local composite is still in flight";
                    log.Warning("[Proteus] actor-host local takeover: old local composite still in flight after 5s; not marking ready");
                    return;
                }
                WriteManagedModJson(new Dictionary<string, string>());
                penumbra.ReloadModDirectory(SidecarDiscoveryService.ManagedModDir);
                RememberHostDecision(gearWanted: false, shellBuilt: false, onFacewear: false, carrierSlots: []);
                ReloadAndRedraw("actor-host local takeover", userRequested: true);
                _secondSkinActive = false;
                _lastSkinMaterialRedirects = new(StringComparer.OrdinalIgnoreCase);
                _lastHeadRedirects = new(StringComparer.OrdinalIgnoreCase);
                _lastShellRedirects = new(StringComparer.OrdinalIgnoreCase);
                _lastShellHostPaths = new(StringComparer.OrdinalIgnoreCase);
                ClearShellLocators();
                if (collId.HasValue)
                    penumbra.SetModEnabled(collId.Value, SidecarDiscoveryService.ManagedModDir, false);
                if (_actorHostLocalOwned)
                {
                    _actorHostSuppressReady = true;
                    log.Information("[Proteus] actor-host local takeover: old local second-skin withdrawn (player collection {0})", collId?.ToString() ?? "unknown");
                }
            }
            catch (Exception ex)
            {
                _actorHostSuppressError = ex.Message;
                log.Error(ex, "[Proteus] actor-host local takeover: withdrawing old local second-skin failed");
            }
            finally { _actorHostCleanupRunning = false; }
        });
        return false;
    }

    /// <summary>Release the suppression flag. The caller must already have rolled back every actor-host session
    /// (TrackedCount==0); otherwise old and new paths could overlap. If <paramref name="reenableOldPipeline"/> is true
    /// and the plugin is still enabled, the old managed mod is re-enabled and a fresh old-path composite is triggered.</summary>
    public bool ReleaseActorHostSuppression(bool reenableOldPipeline)
    {
        if (!_actorHostLocalOwned) return true;
        if (_actorHostCleanupRunning) return false;   // never release while the withdrawal task is still writing/disabling
        _actorHostLocalOwned = false;
        _actorHostSuppressReady = false;
        _actorHostSuppressError = null;
        if (!reenableOldPipeline || _disposed || !penumbra.IsAvailable) return true;

        var collId = penumbra.GetPlayerCollectionId();
        _ = Task.Run(() =>
        {
            try
            {
                EnsureManagedModExists();
                if (collId.HasValue)
                    penumbra.SetModEnabled(collId.Value, SidecarDiscoveryService.ManagedModDir, true);
                TriggerRecomposite("actor-host takeover ended", 0);
                log.Information("[Proteus] actor-host local takeover released: old local second-skin re-enabled");
            }
            catch (Exception ex) { log.Error(ex, "[Proteus] actor-host local takeover: re-enabling old local second-skin failed"); }
        });
        return true;
    }

    /// <summary>
    /// M6/P2: remove the carriers the old local path RECORDED equipping, without trusting a possibly stale resource walk.
    /// The old glasses carrier is the Gold Eyepatch (e5521 v0003); if left on while the old e5521 redirect is withdrawn it
    /// becomes a visible eyepatch on the local player. The ring/ear slots are ordinary items recorded in config. Removal
    /// failures leave the records in place so BeginActorHostSuppression stays not-ready (fail-closed) and can be retried.
    /// </summary>
    private void ForceRemoveRecordedCarriersForActorHost()
    {
        try
        {
            if (_injectedGlasses)
            {
                if (InvisibleGlasses.Resolve(Plugin.DataManager, log) is not { } g)
                {
                    log.Warning("[Proteus] actor-host local takeover: cannot resolve the recorded glasses carrier; leaving its record for retry");
                }
                else
                {
                    var worn = WornGlassesRow();
                    if (worn == null)
                    {
                        log.Warning("[Proteus] actor-host local takeover: cannot read current glasses slot; will retry rather than clearing a possibly-user-worn item");
                    }
                    else if (worn != g.ItemId)
                    {
                        // Our record is stale and the current glasses are someone else's (or empty): never write 0 here.
                        _injectedGlasses = false;
                        log.Information("[Proteus] actor-host local takeover: recorded glasses carrier is not worn (current item #{0}, ours #{1}); cleared stale record without touching the slot", worn, g.ItemId);
                    }
                    else
                    {
                        log.Information("[Proteus] actor-host local takeover: force-removing recorded glasses carrier (e{0:D4}, item #{1})", InvisibleGlasses.PreferredModelSet, g.ItemId);
                        if (SetGlassesOnFramework(0))
                            _injectedGlasses = false;
                    }
                }
            }
        }
        catch (Exception ex) { log.Warning(ex, "[Proteus] actor-host local takeover: force-removing glasses carrier failed"); }

        try
        {
            var recorded = _injectedCarrierSlots.ToList();
            if (recorded.Count > 0)
                log.Information("[Proteus] actor-host local takeover: force-removing recorded carrier slots [{0}]", string.Join(",", recorded));
            foreach (var (slot, eqdpSlot, _) in InvisibleRing.CarrierSlots)
            {
                if (!recorded.Contains(slot, StringComparer.Ordinal)) continue;
                if (InvisibleRing.ResolveFor(Plugin.DataManager, log, slot) is not { } r)
                {
                    log.Warning("[Proteus] actor-host local takeover: cannot resolve recorded carrier slot {0}; leaving its record for retry", slot);
                    continue;
                }
                var worn = GlamourerSlotItem(eqdpSlot);
                if (worn == null)
                {
                    log.Warning("[Proteus] actor-host local takeover: cannot read current slot {0}; will retry rather than clearing a possibly-user-worn item", slot);
                    continue;
                }
                if (worn != r.ItemId)
                {
                    MarkCarrierRemoved(slot);
                    log.Information("[Proteus] actor-host local takeover: recorded carrier slot {0} is not worn (current item #{1}, ours #{2}); cleared stale record without touching the slot", slot, worn, r.ItemId);
                    continue;
                }
                log.Information("[Proteus] actor-host local takeover: force-removing recorded carrier slot {0} (item #{1})", slot, r.ItemId);
                if (SetAccessoryOnFramework(0, slot))
                {
                    _carrierRemovedAt[slot] = Environment.TickCount64;
                    MarkCarrierRemoved(slot);
                }
            }
        }
        catch (Exception ex) { log.Warning(ex, "[Proteus] actor-host local takeover: force-removing recorded carrier slots failed"); }
    }
}
