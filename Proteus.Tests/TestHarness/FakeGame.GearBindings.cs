using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Proteus.TestHarness;

namespace Proteus.Tests.TestHarness;

/// <summary>Where a scripted gear quiesce throws (D16): before the hold, or after it.</summary>
internal enum QuiesceThrow { No, BeforeHeld, AfterHeld }

/// <summary>
/// The gear-binding side of <see cref="FakeGame"/>. Scripted by default; with <see cref="GearHarness"/> set it runs the
/// real harness core over a real engine and tick, and <see cref="PermanentSource"/>/<see cref="PermanentSink"/> share the
/// engine's fake port with the harness's permanent-setting reads and writes.
/// </summary>
internal sealed partial class FakeGame
{
    public GearBindingHarness? GearHarness { get; set; }
    public Action<IGearWriteObserver?>? InstallObserver { get; set; }
    public Func<IReadOnlyDictionary<string, PermanentSetting>?>? PermanentSource { get; set; }
    public Func<string, PermanentSetting, string?>? PermanentSink { get; set; }

    // Scripted.
    public bool GearPending { get; set; }
    public bool GearHarnessStateValue { get; set; }
    public bool GearHeldValue { get; set; }
    public QuiesceThrow QuiesceThrows { get; set; }
    public bool HeldThrows { get; set; }
    public GearQuiesceReport QuiesceAnswer { get; set; } = new("none", 0, 0, 0, false);
    public bool? GearOverrideValue { get; set; }
    public bool GearConfigOn { get; set; }
    public bool RecordsEquipsValue { get; set; }
    public int GearSessionCountValue { get; set; }
    public Func<string, ulong, IReadOnlyList<string>, bool, GearHarnessResult>? BindAnswer { get; set; }
    public Func<string, ulong?, GearHarnessResult>? UnbindAnswer { get; set; }
    public List<(string Slot, ulong Item, List<string> Mods, bool SwitchOff)> GearBinds { get; } = [];

    public int GearQuiesces, GearEnds;
    public List<bool> GearReleases { get; } = [];
    public IGearWriteObserver? GearObserver { get; private set; }

    /// <summary>The end-harness call left release work in place (a pending release, EDGE-64).</summary>
    public bool EndHarnessKeptReleaseWork { get; private set; }

    public object GearBindingView(bool names, Func<string, string> scrub)
    {
        Fw(nameof(GearBindingView));
        return GearHarness?.View(names, scrub, _ => names ? "Secret Shorts" : null) ?? new { mode = "running" };
    }

    public bool GearBindingSet(bool enabled)
    {
        Fw(nameof(GearBindingSet));
        if (GearHarness != null) return GearHarness.SetOverride(enabled);
        bool before = GearOverrideValue ?? GearConfigOn;
        GearOverrideValue = enabled;
        return before;
    }

    public bool? GearBindingOverride => GearHarness != null ? GearHarness.Override : GearOverrideValue;
    public int GearBindingSessionCount => GearHarness?.SessionBindings ?? GearSessionCountValue;
    public bool GearBindingRecordsEquips => GearHarness?.RecordsEquips ?? RecordsEquipsValue;

    public GearHarnessResult GearBindingBind(string slot, ulong item, IReadOnlyList<string> mods, bool switchOffOthers)
    {
        Fw(nameof(GearBindingBind));
        GearBinds.Add((slot, item, mods.ToList(), switchOffOthers));
        if (BindAnswer != null) return BindAnswer(slot, item, mods, switchOffOthers);
        if (GearHarness != null)
        {
            var b = new GearBinding { Slot = slot, ItemId = item, ItemName = "Secret Shorts", SwitchOffOthers = switchOffOthers };
            foreach (var m in mods) b.Mods.Add(new ProteusModBinding { ModDirectory = m, Enabled = true, Priority = 9 });
            return GearHarness.Bind(b);
        }
        GearSessionCountValue++;
        return GearHarnessResult.Ok(new { slot, item, mods = mods.Count, replaced = false });
    }

    public GearHarnessResult GearBindingUnbind(string slot, ulong? wornItem)
    {
        Fw(nameof(GearBindingUnbind));
        if (UnbindAnswer != null) return UnbindAnswer(slot, wornItem);
        if (GearHarness != null) return GearHarness.UnbindSlot(slot, wornItem);
        if (GearSessionCountValue == 0) return GearHarnessResult.Fail(409, "not-session", "no session binding");
        GearSessionCountValue--;
        return GearHarnessResult.Ok(new GearUnbound(slot, wornItem ?? 0));
    }

    public bool GearBindingPending => GearHarness?.Pending ?? GearPending;
    public bool GearBindingHarnessState => GearHarness?.State ?? GearHarnessStateValue;

    public bool GearBindingHeld
    {
        get
        {
            if (HeldThrows) throw new InvalidOperationException("held unreadable");
            return GearHarness?.Held ?? GearHeldValue;
        }
    }

    public GearQuiesceReport GearBindingQuiesce()
    {
        Fw(nameof(GearBindingQuiesce));
        GearQuiesces++;
        if (QuiesceThrows == QuiesceThrow.BeforeHeld) throw new InvalidOperationException("quiesce failed early");
        if (GearHarness != null)
        {
            var r = GearHarness.Quiesce();
            if (QuiesceThrows == QuiesceThrow.AfterHeld) throw new InvalidOperationException("quiesce failed late");
            return r;
        }
        GearHeldValue = true;
        if (QuiesceThrows == QuiesceThrow.AfterHeld) throw new InvalidOperationException("quiesce failed late");
        GearOverrideValue = null;
        GearSessionCountValue = 0;
        return QuiesceAnswer;
    }

    public void GearBindingRelease(bool putBackCompleted)
    {
        Fw(nameof(GearBindingRelease));
        GearReleases.Add(putBackCompleted);
        if (GearHarness != null) { GearHarness.Release(putBackCompleted); return; }
        GearHeldValue = false;
    }

    public void GearBindingEndHarness()
    {
        Fw(nameof(GearBindingEndHarness));
        GearEnds++;
        if (GearHarness != null)
        {
            GearHarness.EndHarness();
            EndHarnessKeptReleaseWork = GearHarness.State;
            return;
        }
        if (GearHeldValue) GearReleases.Add(false);
        GearHeldValue = false;
        GearHarnessStateValue = false;
    }

    public IGearWriteObserver? GearWriteObserver
    {
        set
        {
            GearObserver = value;
            InstallObserver?.Invoke(value);
        }
    }
}
