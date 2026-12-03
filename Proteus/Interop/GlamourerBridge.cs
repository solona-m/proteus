using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;
using Proteus.Interop.Ipc;

namespace Proteus.Interop;

public class GlamourerBridge : IDisposable
{
    private readonly IPluginLog log;
    private readonly IObjectTable objectTable;
    private readonly IDalamudPluginInterface pluginInterface;

    private readonly GlamourerStateChangedWithType? stateChangedSub;
    private readonly GlamourerStateFinalized? stateFinalizedSub;

    // When we last called ReapplyPlayerState, so its own finalization echo can be filtered out. The window
    // only has to cover Glamourer raising the event for a call we just made, not any real user action.
    private const int OwnReapplyEchoMs = 250;
    private long lastOwnReapplyTick;

    // When someone OTHER than us last had Glamourer reapply the local player: with the Gearset finalization
    // after it, the only evidence of an automation design apply (DesignBindingService.IsInferredAutomationApply).
    private long lastForeignReapplyTick;
    private readonly GlamourerGetDesignList getDesignList;
    private readonly GlamourerGetDesignJObject getDesignJObject;
    private readonly GlamourerGetState getState;
    private readonly GlamourerReapplyState reapplyState;
    private readonly GlamourerSetBonusItem setBonusItem;
    private readonly GlamourerSetItem setItem;

    public bool IsAvailable { get; private set; }

    /// <summary>Fired when Glamourer applies a design, resets, or reapplies state on the local player.</summary>
    public event Action? LocalPlayerStateChanged;

    /// <summary>
    /// The local player's state finished a Glamourer operation, carrying which one; fires once per operation. Design
    /// binding listens here: <see cref="StateChangeType"/> cannot tell an automation apply from a revert.
    /// </summary>
    public event Action<StateFinalizationType>? LocalPlayerStateFinalized;

    /// <summary>
    /// Fired when the local player's Model or EntireCustomize changes, which may change the race/body materials
    /// without changing the mod set. Consumers should recomposite unconditionally.
    /// </summary>
    public event Action? LocalPlayerCustomizationChanged;

    /// <summary>
    /// Fired when ONE customize value changes in place on the local player (no redraw, so nothing else notices).
    /// A dragged slider produces a stream; consumers must debounce.
    /// </summary>
    public event Action? LocalPlayerCustomizeChanged;

    /// <summary>
    /// Fired when Glamourer changes an equipped or bonus item on the local player: the only route an equipment
    /// change has to the compositor. Fires per slot, so treat it as ambient.
    /// </summary>
    public event Action? LocalPlayerEquipmentChanged;

    /// <summary>
    /// Every per-field state change on the local player, unfiltered. Raised synchronously inside Glamourer's
    /// operation, so a design apply's burst arrives BEFORE its <see cref="LocalPlayerStateFinalized"/>.
    /// </summary>
    public event Action<StateChangeType>? LocalPlayerStateChangedAny;

    public GlamourerBridge(IDalamudPluginInterface pluginInterface, IObjectTable objectTable, IPluginLog log)
    {
        this.log             = log;
        this.objectTable     = objectTable;
        this.pluginInterface = pluginInterface;

        // Creating a gate only asks Dalamud for it (safe even if Glamourer is absent);
        // the Invoke() calls below are individually guarded.
        getDesignList    = new GlamourerGetDesignList(pluginInterface);
        getDesignJObject = new GlamourerGetDesignJObject(pluginInterface);
        getState         = new GlamourerGetState(pluginInterface);
        reapplyState     = new GlamourerReapplyState(pluginInterface);
        setBonusItem     = new GlamourerSetBonusItem(pluginInterface);
        setItem          = new GlamourerSetItem(pluginInterface);

        try
        {
            stateChangedSub   = new GlamourerStateChangedWithType(pluginInterface, OnStateChanged);
            stateFinalizedSub = new GlamourerStateFinalized(pluginInterface, OnStateFinalized);
            IsAvailable = true;
            log.Information("[Proteus] Glamourer IPC subscribed.");
        }
        catch (Exception ex)
        {
            log.Warning("[Proteus] Glamourer IPC unavailable — Glamourer design changes won't auto-trigger recomposite. {0}", ex.Message);
        }
    }

    /// <summary>Glamourer's designs directory ({guid}.json, beside Proteus's config dir), or null.</summary>
    public string? DesignsDirectory
    {
        get
        {
            try
            {
                var parent = pluginInterface.ConfigDirectory.Parent;
                return parent == null ? null : Path.Combine(parent.FullName, "Glamourer", "designs");
            }
            catch { return null; }
        }
    }

    /// <summary>The user's <c>GlamourerDesignDirOverride</c>, when set; assigned once at startup.</summary>
    public string? DesignsDirectoryOverride { get; set; }

    /// <summary>Where design files actually live: the override if set, else the derived path. Every consumer uses this.</summary>
    public string? EffectiveDesignsDirectory
        => string.IsNullOrWhiteSpace(DesignsDirectoryOverride) ? DesignsDirectory : DesignsDirectoryOverride;

    /// <summary>Glamourer's design list (GUID → display name); empty on failure.</summary>
    public Dictionary<Guid, string> GetDesigns()
    {
        try { return getDesignList.Invoke() ?? new(); }
        // Log the exception object: an IPC failure's message is a constant, the cause is the inner exception.
        catch (Exception ex) { log.Warning(ex, "[Proteus] GetDesignList failed"); return new(); }
    }

    /// <summary>Whether the stack trace for a GetDesignJObject failure has been logged this session.</summary>
    private int loggedDesignIpcFailure;

    /// <summary>
    /// The serialized data for a single design, or null on failure. Falls back to the design's file on disk, which
    /// has the same shape, because Glamourer's IPC serializer fails for some designs.
    /// </summary>
    public JObject? GetDesign(Guid id)
    {
        try { return getDesignJObject.Invoke(id); }
        catch (Exception ex)
        {
            // The stack once per session, then a one-liner: it is the same Glamourer defect every time.
            if (Interlocked.Exchange(ref loggedDesignIpcFailure, 1) == 0)
                log.Warning(ex, "[Proteus] GetDesignJObject failed for {0} — reading the design file instead. "
                              + "This is a Glamourer serialization fault, logged once per session", id);
            else
                log.Debug("[Proteus] GetDesignJObject failed for {0} — reading the design file instead", id);

            return ReadDesignFile(id);
        }
    }

    /// <summary>The design's own JSON from Glamourer's config folder, or null if it can't be read.</summary>
    private JObject? ReadDesignFile(Guid id)
    {
        try
        {
            if (EffectiveDesignsDirectory is not { } dir) return null;
            var path = Path.Combine(dir, id.ToString("D") + ".json");
            if (!File.Exists(path)) return null;
            return JObject.Parse(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] Could not read the design file for {0} either", id);
            return null;
        }
    }

    /// <summary>The current applied state of an object (default: local player, index 0), or null on failure.</summary>
    public JObject? GetObjectState(int objectIndex = 0)
    {
        try
        {
            var (ec, data) = getState.Invoke(objectIndex);
            if (Interlocked.Exchange(ref getStateFailing, 0) == 1) log.Information("[Proteus] GetState recovered");
            return ec == GlamourerApiEc.Success ? data : null;
        }
        catch (Exception ex)
        {
            // Read every composite (the accessory holders, #145): a Warning once per run of failures, Debug after it.
            if (Interlocked.Exchange(ref getStateFailing, 1) == 0) log.Warning(ex, "[Proteus] GetState failed");
            else log.Debug("[Proteus] GetState failed again ({0})", ex.GetType().Name);
            return null;
        }
    }

    private int getStateFailing;

    /// <summary>
    /// Reapply the local player's Glamourer equipment state, reloading each slot in place without a full redraw.
    /// False tells the caller to fall back to a Penumbra redraw.
    /// </summary>
    public bool ReapplyPlayerState()
    {
        if (!IsAvailable) return false;
        try
        {
            // Stamp BEFORE invoking: Glamourer may raise the finalization synchronously, and
            // OnStateFinalized uses this to recognise the echo as ours (see OwnReapplyEchoMs).
            Interlocked.Exchange(ref lastOwnReapplyTick, Environment.TickCount64);

            // Equipment only: omit Customization (avoids Glamourer's customize-redraw path) and
            // Once/Lock (we don't want to fix or lock state, just trigger the in-place reload).
            var ec = reapplyState.Invoke(0, 0, ApplyFlag.Equipment);
            if (ec != GlamourerApiEc.Success)
            {
                // InvalidKey here: another plugin holds a lock on the character's state, so Glamourer refuses us.
                if (ec == GlamourerApiEc.InvalidKey)
                    log.Warning("[Proteus] Glamourer would not reapply the character: another plugin has locked its state. Using a full redraw instead.");
                else
                    log.Debug("[Proteus] ReapplyState -> {0} (falling back to redraw)", ec);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] ReapplyState failed");   // see SetAccessory on logging the object
            return false;
        }
    }

    /// <summary>
    /// Equip a Glasses-slot bonus item on the local player, or clear it with <paramref name="itemId"/> 0. Applied
    /// <see cref="ApplyFlag.Once"/> and unlocked (the caller re-asserts). Framework thread only.
    /// </summary>
    public bool SetGlasses(ulong itemId)
    {
        if (!IsAvailable) return false;
        if (objectTable.LocalPlayer == null) return false;
        try
        {
            GlamourerApiEc ec;
            ownCarrierWriteDepth++;
            try { ec = setBonusItem.Invoke(0, ApiBonusSlot.Glasses, itemId, key: 0, ApplyFlag.Once); }
            finally { ownCarrierWriteDepth--; }
            if (ec != GlamourerApiEc.Success)
            {
                if (ec == GlamourerApiEc.InvalidKey)
                    log.Warning("[Proteus] Glamourer refused glasses item {0}: another plugin has locked the Glasses slot.", itemId);
                else
                    log.Debug("[Proteus] SetBonusItem(Glasses,{0}) -> {1}", itemId, ec);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] SetBonusItem(Glasses,{0}) failed", itemId);   // see SetAccessory
            return false;
        }
    }

    /// <summary>
    /// Both dye channels set to "no dye". A List, never a <c>byte[]</c>: IPC round-trips through Newtonsoft, which
    /// serialises a byte array as base64, and an empty list reaches Glamourer as null and crashes it.
    /// </summary>
    private static readonly List<byte> NoStains = [0, 0];

    /// <summary>
    /// Equip an item in a ring slot, or clear it with <paramref name="itemId"/> 0; same contract as
    /// <see cref="SetAccessory"/>.
    /// </summary>
    public bool SetRing(ulong itemId, bool leftHand)
        => SetAccessory(itemId, leftHand ? "ril" : "rir");

    /// <summary>
    /// Unequip one gear slot on the local player, by its Glamourer design name ("Head" … "LFinger"). Item 0 is
    /// Glamourer's "Nothing" for the slot. <see cref="ApplyFlag.Once"/> and unlocked, as <see cref="SetAccessory"/>:
    /// the next design or revert decides the slot again. Framework thread only.
    /// </summary>
    public bool UnequipSlot(string slotName)
    {
        if (!IsAvailable || objectTable.LocalPlayer == null) return false;
        if (!Enum.TryParse<ApiEquipSlot>(slotName, out var slot) || slot is ApiEquipSlot.Unknown or ApiEquipSlot.MainHand or ApiEquipSlot.OffHand)
        {
            log.Warning("[Proteus] UnequipSlot: not an unequippable slot \"{0}\"", slotName);
            return false;
        }
        try
        {
            var ec = setItem.Invoke(0, slot, 0, NoStains, key: 0, ApplyFlag.Once);   // NoStains: see there
            if (ec != GlamourerApiEc.Success)
            {
                log.Debug("[Proteus] UnequipSlot({0}) -> {1}", slot, ec);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] UnequipSlot({0}) failed", slot);   // see SetAccessory on logging the object
            return false;
        }
    }

    /// <summary>Two dyes as Glamourer's <c>SetItem</c> wants them: a two-element list, never an empty one (see NoStains).</summary>
    internal static List<byte> StainList(byte stain1, byte stain2) => [stain1, stain2];

    /// <summary>
    /// Equip an item (or a Glamourer custom id) in one of the ten gear slots by Glamourer's slot name ("Body",
    /// "RFinger", …), with <see cref="ApplyFlag.Once"/>, key 0 and no lock: the general form of <see cref="SetAccessory"/>.
    /// Null when Glamourer is unavailable, there is no player, the slot is not a gear slot, or the call threw; else
    /// Glamourer's answer. Framework thread.
    /// </summary>
    public GlamourerApiEc? SetGearItem(string slotName, ulong itemId, byte stain1, byte stain2)
    {
        if (!IsAvailable || objectTable.LocalPlayer == null) return null;
        if (!Enum.TryParse<ApiEquipSlot>(slotName, out var slot)
            || slot is ApiEquipSlot.Unknown or ApiEquipSlot.MainHand or ApiEquipSlot.OffHand)
            return null;
        try { return setItem.Invoke(0, slot, itemId, StainList(stain1, stain2), key: 0, ApplyFlag.Once); }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] SetItem({0},{1}) failed", slot, itemId);
            return null;
        }
    }

    /// <summary>
    /// Glamourer's equip slot for an accessory slot suffix ("rir", "ril", "wrs", "nek", "ear"); Unknown for anything else.
    /// </summary>
    internal static ApiEquipSlot AccessorySlotFor(string slotName) => slotName switch
    {
        "ril" => ApiEquipSlot.LFinger,
        "rir" => ApiEquipSlot.RFinger,
        "wrs" => ApiEquipSlot.Wrists,
        "nek" => ApiEquipSlot.Neck,
        "ear" => ApiEquipSlot.Ears,
        _     => ApiEquipSlot.Unknown,
    };

    /// <summary>
    /// Equip an item in an accessory slot ("rir", "ril", "wrs", "nek", "ear"), as <see cref="SetGlasses"/>. The slot
    /// must match the one the shell was published for: the game only loads the one it asked for.
    /// </summary>
    public bool SetAccessory(ulong itemId, string slotName)
    {
        if (!IsAvailable) return false;
        // Nothing to equip on without a drawn player, and no reason to pay the IPC to be told so.
        if (objectTable.LocalPlayer == null) return false;
        var slot = AccessorySlotFor(slotName);
        if (slot == ApiEquipSlot.Unknown)
        {
            log.Warning("[Proteus] SetAccessory: unknown slot \"{0}\"", slotName);
            return false;
        }
        try
        {
            // Two explicit zero stains, not an empty list (see NoStains).
            GlamourerApiEc ec;
            ownCarrierWriteDepth++;
            try { ec = setItem.Invoke(0, slot, itemId, NoStains, key: 0, ApplyFlag.Once); }
            finally { ownCarrierWriteDepth--; }
            if (ec != GlamourerApiEc.Success)
            {
                if (ec == GlamourerApiEc.InvalidKey)
                    log.Warning("[Proteus] Glamourer refused item {1} in the {0} slot: another plugin has locked that slot.", slot, itemId);
                else
                    log.Debug("[Proteus] SetItem({0},{1}) -> {2}", slot, itemId, ec);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            // The exception object, not ex.Message: a TargetInvocationException's message is a constant.
            log.Warning(ex, "[Proteus] SetItem({0},{1}) failed", slot, itemId);
            return false;
        }
    }

    /// <summary>
    /// Glamourer finished an operation on the local player, once per operation; drives design binding
    /// (<see cref="DesignBindingService.IsApplySignal(StateFinalizationType)"/>).
    /// </summary>
    private void OnStateFinalized(nint address, StateFinalizationType type)
    {
        var localPlayer = objectTable.LocalPlayer;
        if (localPlayer == null || localPlayer.Address != address) return;

        // Swallow the Reapply echo of our own ReapplyPlayerState; only Reapply, so a real design apply in the
        // same window is still delivered.
        if (type == StateFinalizationType.Reapply && WithinOwnReapplyEcho())
        {
            log.Debug("[Proteus] glamourer signal: finalized=Reapply (our own reapply echo, ignored)");
            return;
        }

        log.Information("[Proteus] glamourer signal: finalized={0}", type);
        LocalPlayerStateFinalized?.Invoke(type);
    }

    private bool WithinOwnReapplyEcho()
    {
        if (Environment.TickCount64 < Interlocked.Read(ref ownEchoUntil)) return true;
        var since = unchecked(Environment.TickCount64 - Interlocked.Read(ref lastOwnReapplyTick));
        return since >= 0 && since < OwnReapplyEchoMs;
    }

    /// <summary>Until this tick, a reapply of the local player is one Proteus caused without calling it itself.</summary>
    private long ownEchoUntil;

    /// <summary>
    /// Glamourer will reapply the local player on its own because of a Penumbra temporary mod change Proteus made;
    /// treat its signals as our own echo until <paramref name="untilTick"/>.
    /// </summary>
    public void ExpectOwnReapplyUntil(long untilTick) => Interlocked.Exchange(ref ownEchoUntil, untilTick);

    /// <summary>
    /// How long ago someone other than Proteus had Glamourer reapply the local player, or <see cref="long.MaxValue"/>.
    /// Half of <see cref="DesignBindingService.IsInferredAutomationApply"/>; meaningless on its own.
    /// </summary>
    public long MsSinceForeignReapply
    {
        get
        {
            var stamp = Interlocked.Read(ref lastForeignReapplyTick);
            if (stamp == 0) return long.MaxValue;                  // never seen one
            var since = unchecked(Environment.TickCount64 - stamp);
            return since < 0 ? long.MaxValue : since;              // clock went backwards: treat as never
        }
    }

    /// <summary>
    /// Our carrier write (SetAccessory/SetGlasses) is in progress on THIS thread. Glamourer raises StateChanged
    /// synchronously inside the call, so an Equip seen while it is set is our own echo; thread-static, so an Equip raised
    /// on another thread meanwhile is still the player's. Fails open if Glamourer ever delivers asynchronously.
    /// </summary>
    [ThreadStatic] private static int ownCarrierWriteDepth;

    private void OnStateChanged(nint address, StateChangeType changeType)
    {
        var localPlayer = objectTable.LocalPlayer;
        if (localPlayer == null || localPlayer.Address != address) return;

        log.Debug("[Proteus] glamourer signal: changeType={0}", changeType);

        // Stamp before the filtering below: a Reapply we did not cause is the first half of the automation-apply
        // signature (DesignBindingService.IsInferredAutomationApply).
        if (changeType is StateChangeType.Reapply && !WithinOwnReapplyEcho())
            Interlocked.Exchange(ref lastForeignReapplyTick, Environment.TickCount64);

        // Every change, before the echo suppression below: design binding must hear all of them, ours included.
        LocalPlayerStateChangedAny?.Invoke(changeType);

        // Model/EntireCustomize can change race/body without touching mod settings.
        if (changeType is StateChangeType.Model or StateChangeType.EntireCustomize)
        {
            LocalPlayerCustomizationChanged?.Invoke();
            return;
        }

        // An equipped or bonus item moved: BonusItem matters too, since a shell can be hosted on the facewear slot.
        if (changeType is StateChangeType.Equip or StateChangeType.BonusItem)
        {
            // Our own reapply sends an Equip for every slot; passing those on would set off composite after composite.
            // The cost: a player's own equip that lands inside that short window waits for the next trigger.
            // Our own carrier write sends the same signal, on the writing thread, while the call is still running.
            bool carrierWrite = ownCarrierWriteDepth > 0;
            if (!GlamourerSignals.RaisesEquipmentChange(changeType, WithinOwnReapplyEcho(), carrierWrite))
            {
                if (carrierWrite)
                    log.Debug("[Proteus] glamourer signal: {0} came from our own carrier write, skipped", changeType);
                return;
            }

            LocalPlayerEquipmentChanged?.Invoke();
            return;
        }

        // A single customize value changed in place (a hairstyle change arrives only this way).
        if (changeType is StateChangeType.Customize)
        {
            LocalPlayerCustomizeChanged?.Invoke();
            return;
        }

        // Only care about state-wide changes that can affect which mods are active.
        if (changeType is not (StateChangeType.Design or StateChangeType.Reset or StateChangeType.Reapply))
            return;

        LocalPlayerStateChanged?.Invoke();
    }

    public void Dispose()
    {
        stateChangedSub?.Dispose();
        stateFinalizedSub?.Dispose();
    }
}
