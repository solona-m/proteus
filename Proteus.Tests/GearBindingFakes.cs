using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Penumbra.Api.Enums;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// A Penumbra collection for the gear-binding engine, following <c>CollectionEditor</c>: a setter whose value equals the
/// effective (inherited, or unset) one answers <c>NothingChanged</c> and creates no setting of the mod's own; otherwise the
/// mod gets its own setting filled from the inherited values (or the defaults) and the value is set. An unset option group's
/// value is the group's default; an unset enabled state and priority are false and 0. Unconfigured mods are absent from
/// <see cref="PermanentSettings"/>. Groups are found by exact name, as Penumbra's single-option write does.
/// </summary>
internal sealed class FakeGearPort : IGearBindingPort
{
    public sealed class Setting
    {
        public bool Enabled;
        public int Priority;
        public Dictionary<string, List<string>> Options = new(StringComparer.Ordinal);

        public Setting Copy() => new()
        {
            Enabled = Enabled, Priority = Priority,
            Options = Options.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal),
        };
    }

    /// <summary>A mod's option groups, in order, with each group's options and default selection.</summary>
    public sealed class ModDef
    {
        public List<(string Group, string[] Options, string[] Default)> Groups = new();
    }

    public Guid Coll = new("11111111-1111-1111-1111-111111111111");
    public bool CollectionUnreadable;
    public bool SettingsUnreadable;
    public bool SingleReadFails;

    public readonly Dictionary<string, ModDef> Mods = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, Setting> Own = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, Setting> Parent = new(StringComparer.OrdinalIgnoreCase);

    public List<string>? Proteus;
    public HashSet<string> Content = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Pinned = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Temporary = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Unpinned = new();

    /// <summary>Make a write answer an error: (op, mod) → the code, consumed when it fires; op is enabled/priority/options/inherit.</summary>
    public readonly Dictionary<(string Op, string Mod), PenumbraApiEc> FailOnce = new();

    public readonly List<string> Writes = new();
    public int WritesOutsideSuppression;
    public int SettingsReads, SettingReads, CollectionReads, DiscoveryReads;
    public int Recomposites;
    private int suppressDepth;

    public FakeGearObserver? FakeObserver;

    /// <summary>A real observer (the harness's), installed over the fake one.</summary>
    public IGearWriteObserver? RealObserver;
    public IGearWriteObserver? Observer => RealObserver ?? FakeObserver;

    // ── Mod definitions ────────────────────────────────────────────────────────

    public FakeGearPort Mod(string name, params (string Group, string[] Options, string[] Default)[] groups)
    {
        Mods[name] = new ModDef { Groups = groups.ToList() };
        return this;
    }

    public FakeGearPort Set(string mod, bool enabled, int priority, params (string Group, string[] Options)[] options)
    {
        var s = Defaults(mod);
        s.Enabled = enabled;
        s.Priority = priority;
        foreach (var (g, o) in options) s.Options[g] = o.ToList();
        Own[mod] = s;
        return this;
    }

    /// <summary>Rename a group as a mod update would, keeping its options and selection.</summary>
    public void RenameGroup(string mod, string from, string to)
    {
        var def = Mods[mod];
        var i = def.Groups.FindIndex(g => g.Group == from);
        def.Groups[i] = (to, def.Groups[i].Options, def.Groups[i].Default);
        foreach (var s in new[] { Own, Parent })
            if (s.TryGetValue(mod, out var set) && set.Options.Remove(from, out var sel)) set.Options[to] = sel;
    }

    public void AddGroup(string mod, string group, string[] options, string[] def)
    {
        Mods[mod].Groups.Add((group, options, def));
        foreach (var s in new[] { Own, Parent })
            if (s.TryGetValue(mod, out var set)) set.Options[group] = def.ToList();
    }

    private Setting Defaults(string mod)
    {
        var s = new Setting();
        if (Mods.TryGetValue(mod, out var def))
            foreach (var (g, _, d) in def.Groups) s.Options[g] = d.ToList();
        return s;
    }

    /// <summary>The effective value: own, else the parent's, else the defaults.</summary>
    private Setting Effective(string mod)
        => Own.TryGetValue(mod, out var o) ? o : Parent.TryGetValue(mod, out var p) ? p : Defaults(mod);

    private Setting EnsureOwn(string mod)
    {
        if (!Own.TryGetValue(mod, out var o)) Own[mod] = o = Effective(mod).Copy();
        return o;
    }

    public ModSettingState State(string mod)
    {
        if (Own.TryGetValue(mod, out var o)) return ToState(o, false);
        if (Parent.TryGetValue(mod, out var p)) return ToState(p, true);
        return ModSettingState.Unset;
    }

    private static ModSettingState ToState(Setting s, bool inherits)
        => new(s.Enabled, s.Priority,
               ModSettingState.Groups(s.Options.Select(kv => new KeyValuePair<string, IReadOnlyList<string>>(kv.Key, kv.Value.ToList()))),
               inherits);

    // ── Reads ──────────────────────────────────────────────────────────────────

    public Guid? Collection()
    {
        CollectionReads++;
        return CollectionUnreadable ? null : Coll;
    }

    public IReadOnlyDictionary<string, ModSettingState>? PermanentSettings(Guid collection)
    {
        SettingsReads++;
        if (SettingsUnreadable) return null;
        var d = new Dictionary<string, ModSettingState>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Own.Keys.Concat(Parent.Keys).Distinct(StringComparer.OrdinalIgnoreCase)) d[m] = State(m);
        return d;
    }

    public ModSettingState? PermanentSetting(Guid collection, string mod)
    {
        SettingReads++;
        return SingleReadFails ? null : State(mod);
    }

    public bool HeldTemporarily(Guid collection, string mod) => Temporary.Contains(mod);

    /// <summary>Discovery fails outright (null at any strictness).</summary>
    public bool ProteusUnreadable;

    /// <summary>Discovery answers, but Penumbra didn't answer everything (null only for a strict caller).</summary>
    public bool ProteusIncomplete;

    public IReadOnlyList<string>? ProteusMods(bool strict = false)
    {
        DiscoveryReads++;
        if (ProteusUnreadable || (strict && ProteusIncomplete)) return null;
        return Proteus ?? Mods.Keys.ToList();
    }

    public IReadOnlyCollection<string> ContentPublishing(IReadOnlyCollection<string> bound)
        => Content.Where(c => !bound.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();

    public IReadOnlyDictionary<string, HashSet<string>>? OptionCatalogue(string mod)
        => Mods.TryGetValue(mod, out var def)
            ? def.Groups.ToDictionary(g => g.Group, g => g.Options.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal)
            : null;

    // ── Writes ─────────────────────────────────────────────────────────────────

    private bool Fail(string op, string mod, out PenumbraApiEc ec)
    {
        if (FailOnce.Remove((op, mod), out ec)) return true;
        ec = PenumbraApiEc.Success;
        return false;
    }

    private PenumbraApiEc Log(string text, PenumbraApiEc ec)
    {
        Writes.Add($"{text} → {ec}");
        if (suppressDepth == 0) WritesOutsideSuppression++;
        return ec;
    }

    public PenumbraApiEc SetEnabled(Guid collection, string mod, bool enabled)
    {
        if (Fail("enabled", mod, out var f)) return Log($"{mod} enabled={enabled}", f);
        if (Effective(mod).Enabled == enabled) return Log($"{mod} enabled={enabled}", PenumbraApiEc.NothingChanged);
        EnsureOwn(mod).Enabled = enabled;
        return Log($"{mod} enabled={enabled}", PenumbraApiEc.Success);
    }

    public PenumbraApiEc SetPriority(Guid collection, string mod, int priority)
    {
        if (Fail("priority", mod, out var f)) return Log($"{mod} priority={priority}", f);
        if (Effective(mod).Priority == priority) return Log($"{mod} priority={priority}", PenumbraApiEc.NothingChanged);
        EnsureOwn(mod).Priority = priority;
        return Log($"{mod} priority={priority}", PenumbraApiEc.Success);
    }

    public PenumbraApiEc SetOptions(Guid collection, string mod, string group, IReadOnlyList<string> options)
    {
        var text = $"{mod} {group}=[{string.Join(",", options)}]";
        if (Fail("options", mod, out var f)) return Log(text, f);
        if (!Mods.TryGetValue(mod, out var def)) return Log(text, PenumbraApiEc.ModMissing);
        var g = def.Groups.FirstOrDefault(x => x.Group == group);
        if (g.Group == null) return Log(text, PenumbraApiEc.OptionGroupMissing);
        if (options.Any(o => !g.Options.Contains(o))) return Log(text, PenumbraApiEc.OptionMissing);

        var eff = Effective(mod);
        var current = eff.Options.TryGetValue(group, out var c) ? c : g.Default.ToList();
        if (current.Count == options.Count && current.ToHashSet().SetEquals(options)) return Log(text, PenumbraApiEc.NothingChanged);
        EnsureOwn(mod).Options[group] = options.ToList();
        return Log(text, PenumbraApiEc.Success);
    }

    public PenumbraApiEc SetInherited(Guid collection, string mod)
    {
        if (Fail("inherit", mod, out var f)) return Log($"{mod} inherit", f);
        return Log($"{mod} inherit", Own.Remove(mod) ? PenumbraApiEc.Success : PenumbraApiEc.NothingChanged);
    }

    public bool UnpinPreset(string mod)
    {
        if (!Pinned.Remove(mod)) return false;
        Unpinned.Add(mod);
        return true;
    }

    public void Recomposite(string reason) => Recomposites++;

    /// <summary>The causes of the redraws asked for.</summary>
    public readonly List<string> Redraws = new();
    public bool ShipsContent(string mod) => Content.Contains(mod);
    public void RedrawModels(string cause) => Redraws.Add(cause);

    public IDisposable SuppressModSettingEvents()
    {
        suppressDepth++;
        return new Scope(() => suppressDepth--);
    }

    private sealed class Scope(Action done) : IDisposable
    {
        public void Dispose() => done();
    }
}

/// <summary>The harness observer: records Before/After calls, refuses the mods in <see cref="Refuse"/>.</summary>
internal sealed class FakeGearObserver : IGearWriteObserver
{
    public bool Recording { get; set; }
    public readonly Dictionary<string, string> Refuse = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Calls = new();

    public string? Before(Guid collection, string mod)
    {
        Calls.Add($"before {mod}");
        return Refuse.Remove(mod, out var why) ? why : null;
    }

    public void After(Guid collection, string mod) => Calls.Add($"after {mod}");
}

/// <summary>An engine over a <see cref="FakeGearPort"/>, with a bag whose publishes are counted.</summary>
internal sealed class GearRig
{
    public readonly FakeGearPort Port = new();
    public readonly GearBindingStore Store = new();
    public readonly IPluginLog Log = Substitute.For<IPluginLog>();
    public readonly OverlayOverrideBag Bag;
    public readonly GearBindingEngine Engine;
    public int ColorPublishes;
    public int StoreSaves;   // how often the engine asked for gear_bindings.json to be written
    public IReadOnlyDictionary<string, OverlayColorOverride>? PublishedColors;

    /// <summary>Each entry's Original as it was when the entry was created, to check it is never reassigned.</summary>
    private readonly Dictionary<string, ModSettingState> originals = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> playerChanged = new(StringComparer.OrdinalIgnoreCase);

    public GearRig()
    {
        Bag = new OverlayOverrideBag(c => { ColorPublishes++; PublishedColors = c; }, _ => { }, _ => { });
        Engine = new GearBindingEngine(Store, Port, Bag, Log, () => StoreSaves++);
    }

    public static readonly GearKey Shorts = new("Legs", 100);
    public static readonly GearKey Boots  = new("Feet", 200);
    public static readonly GearKey Gloves = new("Hands", 300);
    public static readonly GearKey Top    = new("Body", 400);

    /// <summary>The usual mod: G1 [a,b,c] (default a), G2 [x,y] (default x); its original setting is off, priority 1.</summary>
    public GearRig WithM(string name = "M")
    {
        Port.Mod(name, ("G1", ["a", "b", "c"], ["a"]), ("G2", ["x", "y"], ["x"]));
        Port.Set(name, false, 1, ("G1", ["a"]), ("G2", ["x"]));
        return this;
    }

    public static ProteusModBinding Mod(string dir, bool on, int prio, params (string Group, string[] Options)[] options)
    {
        var m = new ProteusModBinding { ModDirectory = dir, Enabled = on, Priority = prio };
        foreach (var (g, o) in options) m.Options[g] = o.ToList();
        m.Colors.Top = [new ColorTableRowPreset()];
        return m;
    }

    public GearBinding Bind(GearKey key, params ProteusModBinding[] mods) => Bind(key, false, mods);

    public GearBinding Bind(GearKey key, bool switchOffOthers, params ProteusModBinding[] mods)
    {
        var b = new GearBinding { Slot = key.Slot, ItemId = key.ItemId, ItemName = key.Slot.ToLowerInvariant(), SwitchOffOthers = switchOffOthers };
        b.Mods.AddRange(mods);
        Store.Set(b);
        return b;
    }

    public void On(params GearKey[] keys) { Remember(() => Engine.ApplyPlan(new GearPlan([], keys, false))); }
    public void Off(params GearKey[] keys) { Remember(() => Engine.ApplyPlan(new GearPlan(keys, [], false))); }
    public void Swap(GearKey off, GearKey on) { Remember(() => Engine.ApplyPlan(new GearPlan([off], [on], false))); }
    public void Apply(GearKey key) { Remember(() => Engine.ApplyNow(key)); }

    /// <summary>Run an engine operation, recording the port's value of each mod just before the entry it creates.</summary>
    public void Remember(Action op)
    {
        var before = Port.Mods.Keys.ToDictionary(m => m, m => Port.State(m), StringComparer.OrdinalIgnoreCase);
        var had = Engine.Ledger.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        op();
        foreach (var (mod, e) in Engine.Ledger)
            if (!had.Contains(mod) && !originals.ContainsKey(mod)) originals[mod] = before[mod];
        foreach (var gone in originals.Keys.Where(m => !Engine.Ledger.ContainsKey(m)).ToList()) originals.Remove(gone);
        AssertLedger();
    }

    /// <summary>The player changes a mod in Penumbra.</summary>
    public void PlayerSets(string mod, Action<FakeGearPort.Setting> change)
    {
        var own = Port.Own.TryGetValue(mod, out var o) ? o : Port.Own[mod] = new FakeGearPort.Setting();
        change(own);
        playerChanged.Add(mod);
    }

    public ModSettingState M(string mod = "M") => Port.State(mod);

    public int StepCount(string step) => Engine.LastDecision?.Steps.Count(s => s.Step == step) ?? 0;

    public readonly List<GearStep> AllSteps = new();

    /// <summary>Invariant (L) after every step.</summary>
    public void AssertLedger()
    {
        if (Engine.LastDecision is { } d)
            foreach (var s in d.Steps.Where(s => !AllSteps.Contains(s))) AllSteps.Add(s);

        Assert.Empty(Engine.InvariantViolations());
        foreach (var (mod, e) in Engine.Ledger)
        {
            if (originals.TryGetValue(mod, out var o)) Assert.True(ModSettingState.Equivalent(o, e.Original), $"{mod}: Original reassigned");
            if (playerChanged.Contains(mod)) continue;
            var live = Port.State(mod);
            Assert.True(WrittenMatches(e.Written, live), $"{mod}: live {live} != written {e.Written}");
        }
        if (playerChanged.Count == 0) Assert.DoesNotContain(AllSteps, s => s.Step == "left-changed");
    }

    /// <summary>live == Written: enabled, priority, inherits, and every group of Written (names ignoring case).</summary>
    public static bool WrittenMatches(ModSettingState written, ModSettingState live)
    {
        if (written.Enabled != live.Enabled || written.Priority != live.Priority || written.Inherits != live.Inherits) return false;
        foreach (var (g, sel) in written.Options)
        {
            var other = live.Options.FirstOrDefault(kv => string.Equals(kv.Key, g, StringComparison.OrdinalIgnoreCase));
            if (other.Key == null || !sel.ToHashSet().SetEquals(other.Value) || sel.Count != other.Value.Count) return false;
        }
        return true;
    }

    public static string[] Opt(ModSettingState s, string group)
        => s.Options.FirstOrDefault(kv => string.Equals(kv.Key, group, StringComparison.OrdinalIgnoreCase)).Value?.ToArray() ?? [];

    /// <summary>The log lines, formatted.</summary>
    public List<string> Lines(string method = "Information")
        => Log.ReceivedCalls()
              .Where(c => c.GetMethodInfo().Name == method && c.GetArguments().Length >= 1 && c.GetArguments()[0] is string)
              .Select(c =>
              {
                  var args = c.GetArguments();
                  var template = (string)args[0]!;
                  var values = args.Length > 1 && args[1] is object[] arr ? arr : args.Skip(1).ToArray();
                  try { return string.Format(template, values); } catch (FormatException) { return template; }
              })
              .ToList();
}
