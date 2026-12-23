using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// The Bindings tab's row actions and the popup's Bind, checked against <see cref="GearBindingPlanner.Gate"/> before the
/// engine is touched (D10, D30). Free of Dalamud so the rules can be tested.
/// </summary>
public static class GearBindingActions
{
    /// <summary>Apply: only while gear bindings are on and the piece is worn.</summary>
    public static bool ApplyNow(GearBindingEngine engine, bool featureOn, bool worn, GearKey key)
        => GearBindingPlanner.Gate(featureOn, worn) == RowGate.Allowed && engine.ApplyNow(key);

    /// <summary>
    /// Update: save the ticked mods' current state into the binding, only while on and worn. A ticked mod that can't be
    /// captured now (not installed) keeps its old record. The piece is worn, so its mods go off with it, as after Bind.
    /// </summary>
    public static bool Update(GearBindingEngine engine, bool featureOn, bool worn, GearKey key,
        Func<string, ProteusModBinding?> capture, DateTime nowUtc)
    {
        if (GearBindingPlanner.Gate(featureOn, worn) != RowGate.Allowed) return false;
        if (engine.Store.Find(key) is not { } old) return false;
        return engine.Recapture(key, Recaptured(old, capture, nowUtc), worn);
    }

    /// <summary>The same binding with each ticked mod captured again.</summary>
    public static GearBinding Recaptured(GearBinding old, Func<string, ProteusModBinding?> capture, DateTime nowUtc) => new()
    {
        Slot = old.Slot, ItemId = old.ItemId, ItemName = old.ItemName, ModelSet = old.ModelSet,
        SwitchOffOthers = old.SwitchOffOthers, Session = old.Session, CapturedUtc = nowUtc,
        Mods = old.Mods.Select(m => capture(m.ModDirectory) ?? m).ToList(),
    };

    /// <summary>
    /// Bind or replace (the popup, the harness): while off only the store changes; while on, a worn piece's mods go off
    /// with it from now on, and its saved values are written at its next equip or Apply.
    /// </summary>
    public static void Bind(GearBindingEngine engine, bool featureOn, bool worn, GearBinding binding)
    {
        if (featureOn) engine.Recapture(binding.Key, binding, worn);
        else engine.ReplaceStored(binding);
    }

    /// <summary>
    /// Capture every ticked mod for the popup's Bind. All or nothing: when any can't be captured (Penumbra not answering,
    /// the mod gone), the mods are null and <paramref name="failed"/> names them, so a binding is never saved short of
    /// what was ticked.
    /// </summary>
    public static List<ProteusModBinding>? CaptureAll(IEnumerable<string> ticked, Func<string, ProteusModBinding?> capture,
        out List<string> failed)
    {
        var mods = new List<ProteusModBinding>();
        failed = new List<string>();
        foreach (var dir in ticked)
        {
            if (capture(dir) is { } m) mods.Add(m);
            else failed.Add(dir);
        }
        return failed.Count == 0 ? mods : null;
    }

    /// <summary>A new binding for the popup's ticks.</summary>
    public static GearBinding NewBinding(GearKey key, string? itemName, int? modelSet, bool switchOffOthers,
        IEnumerable<ProteusModBinding> mods, DateTime nowUtc) => new()
    {
        Slot = key.Slot, ItemId = key.ItemId, ItemName = itemName, ModelSet = modelSet,
        SwitchOffOthers = switchOffOthers, CapturedUtc = nowUtc, Mods = mods.ToList(),
    };
}
