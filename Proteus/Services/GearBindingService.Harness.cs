#if PROTEUS_TEST_HARNESS
using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>The test harness's door into gear bindings (ADR 0002, D16): compiled only into harness builds.</summary>
public sealed partial class GearBindingService
{
    private GearBindingHarness? harness;

    /// <summary>The harness core over this service's engine and tick. Framework thread.</summary>
    public GearBindingHarness Harness => harness ??= new GearBindingHarness(
        engine, tick, () => FeatureOn, () => config.PluginEnabled && config.GearBindingEnabled,
        () => harnessOverride, v => harnessOverride = v, () => Now);

    /// <summary>The harness's write observer (D23); null when the harness is off.</summary>
    public IGearWriteObserver? HarnessObserver { set => observer = value; }

    /// <summary>The item name the Bindings tab would show, or null before the lookup is ready.</summary>
    public string? HarnessItemName(ulong id) => Names.TryGet(id, out var name, out _) ? name : null;

    /// <summary>
    /// Release after a put-back (D28). On the framework thread it runs now; off it only a request is set, which the next
    /// tick applies first.
    /// </summary>
    public void HarnessRelease(bool putBackCompleted)
    {
        if (framework.IsInFrameworkUpdateThread) Harness.Release(putBackCompleted);
        else tick.RequestRelease(putBackCompleted);
    }

    /// <summary>The harness is stopping (EDGE-64): end its gear state, inline on the framework thread, else by request.</summary>
    public void HarnessEnd()
    {
        if (framework.IsInFrameworkUpdateThread) Harness.EndHarness();
        else tick.RequestEnd();
    }

    /// <summary>A session-only binding of the worn item, each mod captured from live (D16).</summary>
    public GearHarnessResult HarnessBind(GearKey key, IReadOnlyList<string> mods, bool switchOffOthers)
    {
        var captured = new List<ProteusModBinding>();
        foreach (var mod in mods)
        {
            if (CaptureMod(mod) is not { } m)
                return GearHarnessResult.Fail(503, "penumbra-unavailable", $"{mod}'s settings could not be read");
            captured.Add(m);
        }
        int? set = Names.TryGet(key.ItemId, out _, out var s) ? s : null;
        var binding = GearBindingActions.NewBinding(key, HarnessItemName(key.ItemId), set, switchOffOthers, captured, DateTime.UtcNow);
        var r = Harness.Bind(binding);
        if (r.Code == null)
            log.Information("[Proteus] gear-binding: test harness bound {0} for this session ({1} mod(s))", engine.Describe(key), captured.Count);
        return r;
    }
}
#endif
