#if PROTEUS_TEST_HARNESS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace Proteus.Services;

/// <summary>
/// What a harness put-back's gear quiesce did (D16). A count is null when the quiesce threw after holding, so how far it
/// got is unknown.
/// </summary>
public sealed record GearQuiesceReport(string? Override, int? SessionBindings, int? Forgotten, int? Kept, bool? RolledBack)
{
    /// <summary>Nothing to do, or a throw before the hold: nothing was changed.</summary>
    public static readonly GearQuiesceReport Zero = new("none", 0, 0, 0, false);

    /// <summary>A throw after the hold: the counts are unknown.</summary>
    public static readonly GearQuiesceReport Unknown = new(null, null, null, null, null);
}

/// <summary>The session binding an unbind dropped.</summary>
public sealed record GearUnbound(string Slot, ulong Item);

/// <summary>A harness session bind or unbind's answer: an error code (with its message), or the body.</summary>
public sealed record GearHarnessResult(int Status, string? Code, string? Message, object? Body)
{
    public static GearHarnessResult Ok(object body) => new(200, null, null, body);
    public static GearHarnessResult Fail(int status, string code, string message) => new(status, code, message, null);
}

/// <summary>
/// The gear-binding half of the test harness (ADR 0002, D16, D24, D28), free of Dalamud so its tests run it over the real
/// engine and tick: the session toggle override, session-only bindings, the put-back quiesce and release, and the
/// <c>GET /bindings/gear</c> view. Framework thread.
/// </summary>
public sealed class GearBindingHarness(
    GearBindingEngine engine, GearBindingTick tick, Func<bool> featureOn, Func<bool> configEnabled,
    Func<bool?> getOverride, Action<bool?> setOverride, Func<long> now)
{
    private GearBindingStore Store => engine.Store;

    /// <summary>A settle is due (D25): put-back waits for it, other routes answer busy.</summary>
    public bool Pending => tick.Pending;

    /// <summary>The tick is held by a put-back's quiesce (D28).</summary>
    public bool Held => tick.Mode == GearTickMode.Held;

    /// <summary>A snapshot or owed release work: the next put-back must quiesce even with nothing else recorded (D24).</summary>
    public bool State => engine.HasSnapshot || engine.ReleaseOwed;

    public bool? Override => getOverride();

    public int SessionBindings => Store.All.Count(b => b.Session);

    /// <summary>Equips record first while gear bindings are on and any binding exists (D16).</summary>
    public bool RecordsEquips => featureOn() && Store.All.Count > 0;

    /// <summary>Set the session override; answers the effective value before.</summary>
    public bool SetOverride(bool enabled)
    {
        bool before = featureOn();
        setOverride(enabled);
        return before;
    }

    /// <summary>
    /// A session-only binding (D16). Refused on a key with a saved binding; while gear bindings are off only the store
    /// changes (D30), as the UI's Bind does.
    /// </summary>
    public GearHarnessResult Bind(GearBinding binding)
    {
        var added = Store.TryAddSession(binding);
        if (added == SessionAdd.StoredExists)
            return GearHarnessResult.Fail(409, "stored-binding",
                $"{binding.Slot} item {binding.ItemId} has a saved binding; the harness never replaces one");
        GearBindingActions.Bind(engine, featureOn(), tick.IsWorn(binding.Key), binding);
        return GearHarnessResult.Ok(new
        {
            slot = binding.Slot, item = binding.ItemId, mods = binding.Mods.Count, replaced = added == SessionAdd.Replaced,
        });
    }

    /// <summary>
    /// Unbind the slot's session binding: the worn item's when it has one, else the slot's only session binding.
    /// </summary>
    public GearHarnessResult UnbindSlot(string slot, ulong? wornItem)
    {
        if (wornItem is { } w && Store.Find(new GearKey(slot, w)) is { } worn) return Unbind(worn.Key);
        var inSlot = Store.All.Where(b => b.Session && string.Equals(b.Slot, slot, StringComparison.Ordinal)).ToList();
        if (inSlot.Count == 1) return Unbind(inSlot[0].Key);
        return GearHarnessResult.Fail(409, "not-session", inSlot.Count == 0
            ? $"{slot} has no session binding"
            : $"{slot} has {inSlot.Count} session bindings and none is worn; wear the one to unbind");
    }

    /// <summary>Unbind a session binding; a saved one is refused.</summary>
    public GearHarnessResult Unbind(GearKey key)
    {
        if (Store.Find(key) is not { } b)
            return GearHarnessResult.Fail(409, "not-session", $"{key.Slot} item {key.ItemId} has no binding");
        if (!b.Session)
            return GearHarnessResult.Fail(409, "not-session", $"{key.Slot} item {key.ItemId}'s binding is saved, not the session's");
        engine.Unbind(key);
        return GearHarnessResult.Ok(new GearUnbound(key.Slot, key.ItemId));
    }

    /// <summary>
    /// Put-back's first step (D16, D24, D28): cancel the settle and hold, drop the session bindings and the session
    /// override, then roll the engine back to its pre-session snapshot.
    /// </summary>
    public GearQuiesceReport Quiesce()
    {
        tick.EnterHeld();
        string over = getOverride() != null ? "restored" : "none";
        setOverride(null);
        int sessions = Store.RemoveSessionBindings();
        var r = engine.QuiesceHarness(featureOn());
        return new GearQuiesceReport(over, sessions, r.Forgotten, r.Kept, r.RolledBack);
    }

    public void Release(bool putBackCompleted) => tick.Release(putBackCompleted, now());

    public void EndHarness() => tick.EndHarness(now());

    // ── the view ────────────────────────────────────────────────────────────────

    private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static object SettingJson(ModSettingState s) => new
    {
        enabled = s.Enabled, priority = s.Priority, inherits = s.Inherits,
        options = s.Options.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
    };

    private static object Key(GearKey k) => new { slot = k.Slot, item = k.ItemId };

    /// <summary>
    /// <c>GET /bindings/gear</c> (Contract). Item and mod names only with <paramref name="names"/>, scrubbed; nothing is
    /// worn while gear bindings are off (D30).
    /// </summary>
    public object View(bool names, Func<string, string> scrub, Func<ulong, string?> itemName)
    {
        string? N(string? s) => names && s != null ? scrub(s) : null;
        bool on = featureOn();
        var worn = on ? tick.Worn ?? new Dictionary<string, ulong>() : new Dictionary<string, ulong>();
        var d = engine.LastDecision;
        return new
        {
            enabled = configEnabled(), effectiveEnabled = on, sessionOverride = getOverride(),
            storeSha256 = Sha(Store.Serialize()),
            mode = tick.Mode switch
            {
                GearTickMode.FirstBaseline     => "first-baseline",
                GearTickMode.AwaitingDeparture => "awaiting-departure",
                GearTickMode.Held              => "held",
                _                              => "running",
            },
            pending = Pending, releasePending = tick.ReleasePending, releaseOwed = engine.ReleaseOwed,
            snapshot = engine.HasSnapshot, snapshotLedger = engine.SnapshotLedgerCount,
            worn = worn.Where(kv => kv.Value != 0).Select(kv => new { slot = kv.Key, item = kv.Value, name = N(itemName(kv.Value)) }).ToList(),
            bindings = Store.All.Select(b => new
            {
                slot = b.Slot, item = b.ItemId, name = N(itemName(b.ItemId) ?? b.ItemName), session = b.Session,
                mods = names ? b.Mods.Select(m => (object?)scrub(m.ModDirectory)).ToList() : null, modCount = b.Mods.Count,
                switchOffOthers = b.SwitchOffOthers, capturedUtc = b.CapturedUtc,
                sha256 = Sha(JsonConvert.SerializeObject(b)), worn = on && tick.IsWorn(b.Key),
            }).ToList(),
            active = engine.Active.Select(a => new
            {
                slot = a.Key.Slot, item = a.Key.ItemId, seq = a.Seq, overridesOnly = a.OverridesOnly,
                sessionCreated = engine.IsSessionCreated(a.Key),
                claims = a.Claims.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
                                 .Select(c => new { mod = N(c.Key), kind = c.Value == ClaimKind.Explicit ? "explicit" : "implicit" }).ToList(),
            }).ToList(),
            ledger = engine.Ledger.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => new
            {
                mod = N(kv.Key), owner = Key(kv.Value.Owner), kind = kv.Value.Kind == ClaimKind.Explicit ? "explicit" : "implicit",
                turnsOff = kv.Value.TurnsOff,
                writtenGroups = kv.Value.WrittenGroups.OrderBy(g => g, StringComparer.Ordinal).ToList(),
                original = SettingJson(kv.Value.Original), written = SettingJson(kv.Value.Written),
            }).ToList(),
            quiescedKeys = engine.QuiescedKeys.Select(Key).ToList(),
            lastDecision = d == null ? null : new
            {
                atUtc = d.AtUtc, outcome = d.Outcome, slots = d.Slots,
                winners = d.Winners.Select(w => new { mod = N(w.Mod), slot = w.Slot.Slot }).ToList(),
                losers = d.Losers.Select(w => new { mod = N(w.Mod), slot = w.Slot.Slot }).ToList(),
                steps = d.Steps.Select(s => new { mod = N(s.Mod), slot = s.Slot.Slot, step = s.Step }).ToList(),
                skipped = d.Skipped.Select(s => new { mod = N(s.Mod), reason = s.Reason }).ToList(),
                released = d.Released.Select(r => new { slot = r.Key.Slot, item = r.Key.ItemId, from = r.From, result = r.Result }).ToList(),
                automationHoldCapped = d.AutomationHoldCapped,
            },
        };
    }
}
#endif
