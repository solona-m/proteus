using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Proteus.Interop;
using Proteus.Localization;
using static Proteus.Services.VariantRepointPlan;

namespace Proteus.Services;

/// <summary>
/// "Gear variants": when <see cref="Configuration.AutoRepointVariants"/> is on, a worn piece whose mod ships one variant's
/// material folder, worn in a variant that uses another, has every such variant pointed at the mod's folder by IMC
/// entries written into the mod's default data (<see cref="VariantRepointWriter"/>: recorded, undoable) — what TexTools'
/// "Apply to All Variants" does by hand. Turning the setting off only stops further writes.
/// <para/>
/// Orchestration only, as <see cref="ShaderUpgradeWatcher"/>: decisions are in <see cref="VariantRepointPlan"/>, every
/// write and undo in the writer. One run at a time; a run reads the draw object on the framework thread, plans and writes
/// on a worker, and reloads on the framework thread; the worker blocks on its hops, the framework thread never waits.
/// </summary>
public sealed class VariantRepointWatcher : IDisposable
{
    private const long SlowFrameMs = 8;
    private const int BlanksBeforeNone = 4;

    private readonly CompositorService compositor;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly AutoRefitWatcher autoRefit;
    private readonly ShaderUpgradeWatcher shaderUpgrade;
    private readonly Func<string, byte[]?> readGameFile;
    private readonly Configuration config;
    private readonly IPluginLog log;

    private readonly HashSet<string> announced = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> refreshPending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object scheduleSync = new();

    private volatile bool stopped;
    /// <summary>Something was written with no redraw after it (Auto redraw off): until the next redraw, the status says so.</summary>
    private volatile bool awaitingRedraw;
    private bool wasEnabled;
    private Stages wasOn;   // the stages' switches last frame: any one turned on walks (decision 14)
    private long redraws;   // the player's redraws seen, for waiting on one of our own
    private readonly CancellationTokenSource stop = new();
    private int busy, blanks;
    private long walkDueAt, firstRequestAt;

    /// <summary>One worn piece, as QA cross-checks it: the mod it is drawn from, the material folder in use and loaded.</summary>
    public sealed record WornEntry(string? ModDir, string Item, int Variant, int? EffectiveMaterialId, string? LoadedFolder);

    /// <summary>One worn piece whose variants Proteus pointed at its mod's folder.</summary>
    /// <param name="Folders">The material folders Proteus copied the mod's material paths into.</param>
    /// <param name="Variants">The variants those folders fix.</param>
    /// <param name="LegacyImcVariants">Variants with an IMC entry written by build 1428 (record version 1).</param>
    public sealed record RepointedEntry(string ModDir, string Item, int MaterialId, IReadOnlyList<int> Folders,
                                        IReadOnlyList<int> Variants, IReadOnlyList<int>? LegacyImcVariants = null)
    {
        public IReadOnlyList<int> LegacyList => LegacyImcVariants ?? [];
    }

    public sealed record LeftEntry(string ModDir, string Item, string Reason);

    /// <summary>What the last run did.</summary>
    /// <param name="FoldersWritten">Material folders copied into, over every mod changed.</param>
    public sealed record RunInfo(string Kind, int ModsChanged, int FoldersWritten, int Removed, int Kept, int Refused,
                                 bool Reloaded, bool RedrawRequested, DateTime AtUtc, string Message = "",
                                 bool NothingRecorded = false);

    /// <summary>Everything the panel and the harness show, replaced wholesale.</summary>
    public sealed record View(
        bool Enabled = false, bool Busy = false, string Waiting = "none", bool AwaitingRedraw = false,
        IReadOnlyList<WornEntry>? Worn = null, IReadOnlyList<RepointedEntry>? Repointed = null,
        IReadOnlyList<LeftEntry>? Left = null, RunInfo? LastRun = null)
    {
        public IReadOnlyList<WornEntry> WornList => Worn ?? [];
        public IReadOnlyList<RepointedEntry> RepointedList => Repointed ?? [];
        public IReadOnlyList<LeftEntry> LeftList => Left ?? [];
    }

    private volatile View current = new();
    public View Current => current with { Enabled = GearOn, Busy = Volatile.Read(ref busy) != 0 };

    /// <summary>What the old Bibo skin stage shows the panel and the harness, replaced wholesale.</summary>
    internal sealed record OldBiboView(
        bool Enabled = false, bool Busy = false, string Waiting = "none", bool AwaitingRedraw = false,
        IReadOnlyList<OldBiboSkin.OldBiboSkinStage.RenamedRow>? Renamed = null,
        IReadOnlyList<OldBiboSkin.OldBiboSkinStage.LeftRow>? Left = null, RunInfo? LastRun = null)
    {
        public IReadOnlyList<OldBiboSkin.OldBiboSkinStage.RenamedRow> RenamedList => Renamed ?? [];
        public IReadOnlyList<OldBiboSkin.OldBiboSkinStage.LeftRow> LeftList => Left ?? [];
    }

    private volatile OldBiboView oldBibo = new();
    private volatile bool oldBiboAwaitingRedraw;

    internal OldBiboView OldBiboSkinCurrent => oldBibo with
    {
        Enabled = BiboOn, Busy = Volatile.Read(ref busy) != 0, Waiting = current.Waiting, AwaitingRedraw = oldBiboAwaitingRedraw,
    };

    /// <summary>What the last run of "Show necklaces and bracelets" did.</summary>
    /// <param name="Rehost">Moving an overlay off a slot an undo hid: none, running, done or timed-out.</param>
    internal sealed record ShowRunInfo(string Kind, int ModsChanged = 0, int EntriesWritten = 0, int Removed = 0, int Kept = 0,
                                       int Refused = 0, bool Reloaded = false, Reveal Reveal = Reveal.None, bool EntrySeen = true,
                                       string Rehost = "none", bool NothingRecorded = false, DateTime AtUtc = default, string Message = "")
    {
        /// <summary>
        /// The run to show after <paramref name="run"/>: an automatic walk that changed nothing keeps the one before, or the
        /// walk our own reload brings would wipe what a button just did. "Nothing recorded" speaks of the piece worn then, and
        /// reloaded nothing: any walk after it may be about another piece.
        /// </summary>
        internal static ShowRunInfo After(ShowRunInfo? before, ShowRunInfo run)
            => before is { NothingRecorded: false } && run.ModsChanged == 0 && run.Kind == KindName(RunKind.Repoint) ? before : run;
    }

    /// <summary>What the show accessories stage shows the panel and the harness, replaced wholesale.</summary>
    internal sealed record ShowView(
        bool Enabled = false, bool Busy = false, string Waiting = "none", IReadOnlyList<string>? AwaitingLoad = null,
        IReadOnlyList<ShowAccessories.ShowAccessoriesStage.ShownRow>? Shown = null,
        IReadOnlyList<ShowAccessories.ShowAccessoriesStage.LeftRow>? Left = null,
        IReadOnlyList<(string Slot, string By)>? StillHidden = null, ShowRunInfo? LastRun = null)
    {
        public IReadOnlyList<string> AwaitingList => AwaitingLoad ?? [];
        public IReadOnlyList<ShowAccessories.ShowAccessoriesStage.ShownRow> ShownList => Shown ?? [];
        public IReadOnlyList<ShowAccessories.ShowAccessoriesStage.LeftRow> LeftList => Left ?? [];
        public IReadOnlyList<(string Slot, string By)> StillHiddenList => StillHidden ?? [];

        /// <summary>How moving the overlay ended, told only of the undo that asked for it.</summary>
        internal ShowView Rehosted(ShowRunInfo? undo, string result)
            => undo != null && ReferenceEquals(LastRun, undo) ? this with { LastRun = undo with { Rehost = result } } : this;

        /// <summary>The worn pieces changed and no walk will look at them: nothing is known of them any more.</summary>
        internal ShowView Outdated() => this with { AwaitingLoad = null, Shown = null, Left = null, StillHidden = null };
    }

    private volatile ShowView show = new();
    private readonly object showGate = new();

    /// <summary>Replace the view: a run, the overlay's move after it and the game's events all do.</summary>
    private void UpdateShow(Func<ShowView, ShowView> change) { lock (showGate) show = change(show); }

    internal ShowView ShowAccessoriesCurrent => show with
    {
        Enabled = ShowOn, Busy = Volatile.Read(ref busy) != 0, Waiting = current.Waiting,
    };

    private readonly ShowAccessories.ShowAccessoriesStage showStage;
    private readonly HashSet<string> showAnnounced = new(StringComparer.OrdinalIgnoreCase);

    private readonly OldBiboSkin.OldBiboSkinStage oldBiboStage;
    private readonly HashSet<string> oldBiboAnnounced = new(StringComparer.OrdinalIgnoreCase);

    public VariantRepointWatcher(CompositorService compositor, PenumbraBridge penumbra, GlamourerBridge glamourer,
                                 AutoRefitWatcher autoRefit, ShaderUpgradeWatcher shaderUpgrade,
                                 Func<string, byte[]?> readGameFile, Configuration config, IPluginLog log,
                                 PlayerSettingsFilter settings, UVRemapService uvRemap)
    {
        oldBiboStage = new OldBiboSkin.OldBiboSkinStage(
            new OldBiboSkin.OldBiboSkinFileIo(uvRemap),
            new OldBiboSkin.OldBiboSkinPenumbraIo(penumbra, p => Plugin.DataManager?.FileExists(p) == true),
            hop => OnFramework(hop, "old Bibo skin hop"), log);
        showStage = new ShowAccessories.ShowAccessoriesStage(new ShowIo(compositor, readGameFile), log);
        this.settings = settings;
        this.compositor = compositor;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.autoRefit = autoRefit;
        this.shaderUpgrade = shaderUpgrade;
        this.readGameFile = readGameFile;
        this.config = config;
        this.log = log;

        glamourer.LocalPlayerEquipmentChanged += OnEquip;
        glamourer.LocalPlayerStateChangedAny += OnStateChangedAny;
        penumbra.LocalPlayerRedrawn += OnRedrawn;
        penumbra.PlayerCollectionChanged += OnCollectionChanged;
        // Only changes that can reach what the player wears: not sync plugins' collections, not our own mod.
        settings.Passed += OnModSettingChanged;
        penumbra.PenumbraReady += OnPenumbraReady;
        penumbra.ModMoved += OnModMoved;
        Plugin.Framework.Update += OnFrameworkUpdate;
    }

    private readonly PlayerSettingsFilter settings;

    /// <summary>Counts runs for the idle I/O summary; null counts nothing.</summary>
    public IoCounters? Io { get; set; }

    public void Dispose()
    {
        // A run checks this before every item and before its reload hop, and writes nothing more.
        stopped = true;
        stop.Cancel();
        Plugin.Framework.Update -= OnFrameworkUpdate;
        glamourer.LocalPlayerEquipmentChanged -= OnEquip;
        glamourer.LocalPlayerStateChangedAny -= OnStateChangedAny;
        penumbra.LocalPlayerRedrawn -= OnRedrawn;
        penumbra.PlayerCollectionChanged -= OnCollectionChanged;
        settings.Passed -= OnModSettingChanged;
        penumbra.PenumbraReady -= OnPenumbraReady;
        penumbra.ModMoved -= OnModMoved;
    }

    /// <summary>Whether the walk is scheduled at all: any stage's switch is on (decision 14).</summary>
    private bool Enabled => SwitchedOn != Stages.None;

    private Stages SwitchedOn => (GearOn ? Stages.Gear : 0) | (BiboOn ? Stages.OldBibo : 0) | (ShowOn ? Stages.Show : 0);

    /// <summary>Gear variants' own switch: its step, its loop and its writes obey only this.</summary>
    private bool GearOn => config.PluginEnabled && config.AutoRepointVariants;

    /// <summary>The old Bibo skin stage's own switch.</summary>
    private bool BiboOn => config.PluginEnabled && config.AutoOldBiboSkin;

    /// <summary>The show accessories stage's own switch.</summary>
    private bool ShowOn => config.PluginEnabled && config.AutoShowAccessories;

    // ── signals ─────────────────────────────────────────────────────────────

    private void Request(ShaderUpgradePlan.Signal s)
    {
        if (stopped || !Enabled) return;
        lock (scheduleSync)
        {
            var (due, first) = ShaderUpgradePlan.NextDue(Environment.TickCount64, ShaderUpgradePlan.SignalFor(s),
                                                         Interlocked.Read(ref walkDueAt), firstRequestAt);
            firstRequestAt = first;
            Interlocked.Exchange(ref walkDueAt, due);
        }
    }

    private void OnEquip()
    {
        // With the switch off no walk refreshes what a button found.
        if (!ShowOn) UpdateShow(v => v.Outdated());
        oldBiboStage.Memo.ClearGates();
        Request(ShaderUpgradePlan.Signal.Equip);
    }

    private void OnStateChangedAny(Glamourer.Api.Enums.StateChangeType change)
    {
        if (change is Glamourer.Api.Enums.StateChangeType.Equip or Glamourer.Api.Enums.StateChangeType.Stains
            or Glamourer.Api.Enums.StateChangeType.Design or Glamourer.Api.Enums.StateChangeType.Reset
            or Glamourer.Api.Enums.StateChangeType.BonusItem or Glamourer.Api.Enums.StateChangeType.Other)
        {
            // A design or a reset dresses the character without an equip event.
            if (!ShowOn && change is (Glamourer.Api.Enums.StateChangeType.Design or Glamourer.Api.Enums.StateChangeType.Reset))
                UpdateShow(v => v.Outdated());
            oldBiboStage.Memo.ClearGates();
            Request(ShaderUpgradePlan.Signal.Equip);
        }
    }

    private void OnRedrawn()
    {
        // The reload and redraw after our own write have landed: the collection's entries can be judged again.
        // The old Bibo skin memos stay: the walk after our own redraw makes no IPC (decision 18).
        Interlocked.Increment(ref redraws);
        if (!ShowOn) UpdateShow(v => v with { AwaitingLoad = null });
        lock (refreshPending) refreshPending.Clear();
        awaitingRedraw = false;
        oldBiboAwaitingRedraw = false;
        current = current with { AwaitingRedraw = false };
        Request(ShaderUpgradePlan.Signal.Redraw);
    }

    private void OnCollectionChanged()
    {
        oldBiboStage.Memo.ClearGates();
        Request(ShaderUpgradePlan.Signal.Collection);
    }

    private void OnPenumbraReady() => Request(ShaderUpgradePlan.Signal.PenumbraReady);

    private void OnModMoved(string oldDir, string newDir)
    {
        oldBiboStage.Memo.ClearAll();
        Request(ShaderUpgradePlan.Signal.ModMoved);
    }

    private void OnModSettingChanged(ModSettingChange change, string modDirectory)
    {
        oldBiboStage.Memo.ClearGates();
        Request(ShaderUpgradePlan.Signal.ModSetting);
    }

    // ── the frame ───────────────────────────────────────────────────────────

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (stopped) return;
        bool enabled = Enabled;
        switch (ShaderUpgradePlan.Transition(wasEnabled, enabled))
        {
            case ShaderUpgradePlan.TransitionKind.Evaluate:
                wasEnabled = true;
                Request(ShaderUpgradePlan.Signal.Enabled);
                break;
            case ShaderUpgradePlan.TransitionKind.Stop:
                wasEnabled = false;   // stops: nothing already written is touched
                wasOn = Stages.None;
                return;
        }
        if (!enabled) return;
        // One stage switched on while the other was already on: no walk-wide transition, but that stage looks at
        // what is worn now, as it would on its own.
        var on = SwitchedOn;
        if (SwitchRose(wasOn, on)) Request(ShaderUpgradePlan.Signal.Enabled);
        wasOn = on;

        long due = Interlocked.Read(ref walkDueAt);
        if (due == 0 || Environment.TickCount64 < due) return;
        if (Volatile.Read(ref busy) != 0 || penumbra.MovePending) return;
        var a = autoRefit.Activity();
        if (!MayWalk(a.Running, a.Queued, a.WalkDue, a.Undoing, shaderUpgrade.Current.Busy))
        {
            // All three write into worn mods on equip: let the others finish, then look again.
            lock (scheduleSync) Interlocked.Exchange(ref walkDueAt, 0);
            Request(ShaderUpgradePlan.Signal.AutoRefitBusy);
            return;
        }
        lock (scheduleSync) Interlocked.CompareExchange(ref walkDueAt, 0, due);
        Start(RunKind.Repoint);
    }

    /// <summary>Whether a run could start now: nothing of this feature, the shader upgrade or auto refit is working.</summary>
    internal bool OthersBusy()
    {
        var a = autoRefit.Activity();
        return !MayWalk(a.Running, a.Queued, a.WalkDue, a.Undoing, shaderUpgrade.Current.Busy);
    }

    /// <summary>"Repoint what I'm wearing now": lifts the declines on the worn pieces and repoints them.</summary>
    public bool RepointWornNow() => Start(RunKind.RepointNow);

    /// <summary>"Undo for what I'm wearing": takes the worn pieces' entries out and (by default) declines them.</summary>
    public bool UndoWorn(bool decline = true) => Start(RunKind.UndoWorn, decline);

    /// <summary>"Fix what I'm wearing now" (old Bibo skin): lifts the declines, forgets the memos, renames on a fresh check.</summary>
    internal bool FixOldBiboSkinWornNow() => Start(RunKind.OldBiboFixNow);

    /// <summary>"Undo for what I'm wearing" (old Bibo skin): puts the worn files back and (by default) declines them.</summary>
    internal bool UndoOldBiboSkinWorn(bool decline = true) => Start(RunKind.OldBiboUndoWorn, decline);

    /// <summary>"Show for what I'm wearing now": lifts the decline, corrects the worn chest piece and brings the pieces on.</summary>
    internal bool ShowAccessoriesWornNow() => Start(RunKind.ShowNow);

    /// <summary>"Undo for what I'm wearing" (show accessories): puts its entries back and (by default) declines it.</summary>
    internal bool UndoShowAccessoriesWorn(bool decline = true) => Start(RunKind.ShowUndoWorn, decline);

    private bool Start(RunKind kind, bool decline = true)
    {
        if (stopped || Volatile.Read(ref busy) != 0) return false;
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;
        Task.Run(() =>
        {
            Action? after = null;
            try { after = Run(kind, decline); }
            catch (Exception ex) { log.Error(ex, "[Proteus] gear variants: a {0} run failed", kind); }
            finally { Interlocked.Exchange(ref busy, 0); }
            try { after?.Invoke(); }
            catch (Exception ex) { log.Error(ex, "[Proteus] gear variants: what follows a {0} run failed", kind); }
        });
        return true;
    }

    private T OnFramework<T>(Func<T> work, string step)
        => Plugin.Framework.RunOnFrameworkThread(() =>
        {
            var clock = Stopwatch.StartNew();
            var gc = new GcPauseProbe();
            lastReadSubSteps = null;
            try { return work(); }
            finally
            {
                if (clock.ElapsedMilliseconds > SlowFrameMs)
                    log.Warning("[Proteus] gear variants: framework-thread step {0} took {1} ms ({2}gc pause {3} ms)", step,
                        clock.ElapsedMilliseconds, lastReadSubSteps is { } subs ? subs + ", " : "", gc.ElapsedPauseMs);
            }
        }).GetAwaiter().GetResult();

    // ── a run ───────────────────────────────────────────────────────────────

    private sealed record WornState(List<WornItem> Items, string ModsRoot, Dictionary<string, string> ModNames,
                                    Dictionary<string, HashSet<string>> Map);

    private static readonly Regex ModelRe = new(
        @"^chara/(?:equipment|accessory)/(?<tag>[ea]\d{4})/model/c\d{4}\k<tag>_(?<suffix>[a-z]{3})\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MaterialRe = new(
        @"^chara/(?:equipment|accessory)/(?<tag>[ea]\d{4})/material/v(?<v>\d{4})/mt_c\d{4}\k<tag>_(?<suffix>[a-z]{3})_",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>What the framework thread reads for a run: draw objects and game memory only, returned raw.</summary>
    private sealed record RawWorn(string ModsRoot, Dictionary<string, HashSet<string>> Map,
                                  List<EquippedSlotVariants.Slot> Slots);

    /// <summary>
    /// The worn pieces; null when there is nothing to read yet. Only the draw-object and game-memory reads run on the
    /// framework thread (<see cref="ReadWornRaw"/>); the path parse and Penumbra's mod list run here, on the worker.
    /// A user's log showed this step at 302 and 706 ms on the framework thread.
    /// </summary>
    private WornState? ReadWorn()
    {
        var raw = OnFramework(ReadWornRaw, "read");
        if (raw == null) return null;
        var names = penumbra.GetAllModsQuiet() ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return new WornState(WornItems(raw.Slots, raw.Map), raw.ModsRoot, names, raw.Map);
    }

    /// <summary>The framework-thread half of <see cref="ReadWorn"/>, timed per sub-step.</summary>
    private RawWorn? ReadWornRaw()
    {
        var sub = Stopwatch.StartNew();
        var modsRoot = penumbra.GetModDirectory();
        if (ShaderUpgradePlan.WaitingFor(penumbra.IsAvailable, modsRoot) != ShaderUpgradePlan.Waiting.None)
        {
            current = current with { Waiting = "penumbra" };
            Request(ShaderUpgradePlan.Signal.BlankRetry);
            return null;
        }
        var map = penumbra.GetActivePlayerResourceMap();
        long mapMs = sub.ElapsedMilliseconds;
        var models = map?.Values.SelectMany(g => g).Where(g => g.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (map == null || models == null || !DrawnModelPaths.HasBodySlotModel(models))
        {
            if (++blanks < BlanksBeforeNone) Request(ShaderUpgradePlan.Signal.BlankRetry);
            return null;
        }
        blanks = 0;
        var slots = EquippedSlotVariants.Read(Plugin.ObjectTable.LocalPlayer?.Address ?? 0);
        lastReadSubSteps = $"resource map {mapMs} ms, slots {sub.ElapsedMilliseconds - mapMs} ms";
        return new RawWorn(modsRoot!, map, slots);
    }

    /// <summary>The last framework read's sub-step times, for the slow-step warning.</summary>
    private volatile string? lastReadSubSteps;

    /// <summary>The worn gear pieces: each slot's item and variant, with the model it is drawn with and the folder loaded.</summary>
    internal static List<WornItem> WornItems(IEnumerable<EquippedSlotVariants.Slot> slots,
                                             Dictionary<string, HashSet<string>> resourceMap)
    {
        var modelOf = new Dictionary<(string Tag, string Suffix), (string GamePath, string Resolved)>();
        var folderOf = new Dictionary<(string Tag, string Suffix), int>();
        foreach (var (resolved, gamePaths) in resourceMap)
            foreach (var g in gamePaths)
            {
                var p = g.Replace('\\', '/');
                if (ModelRe.Match(p) is { Success: true } m)
                    modelOf[(m.Groups["tag"].Value.ToLowerInvariant(), m.Groups["suffix"].Value.ToLowerInvariant())] = (p, resolved);
                else if (MaterialRe.Match(p) is { Success: true } mt && int.TryParse(mt.Groups["v"].Value, out var v))
                    folderOf[(mt.Groups["tag"].Value.ToLowerInvariant(), mt.Groups["suffix"].Value.ToLowerInvariant())] = v;
            }

        var items = new List<WornItem>();
        foreach (var s in slots)
        {
            if (ItemFor(s.Suffix, s.SetId) is not { } item) continue;
            var key = (item.SetTag, item.Suffix);
            modelOf.TryGetValue(key, out var model);
            items.Add(new WornItem(item, s.Variant, model.GamePath, model.Resolved, s.Glasses,
                                   folderOf.TryGetValue(key, out var f) ? f : null));
        }
        return items;
    }

    private Inputs InputsFor(string modsRoot) => new()
    {
        ModsRoot = modsRoot,
        ManagedRoot = compositor.ManagedModFolder,
        ReadGameFile = readGameFile,
    };

    /// <summary>The root of the mod a worn piece's model comes from, or null.</summary>
    private static string? ModRootOfWorn(WornItem w, string modsRoot)
        => w.ModelResolved != null
           && HatCompatService.InMods(ShaderUpgradePlan.StripPenumbraPrefix(w.ModelResolved), modsRoot, out var root, out _)
            ? root : null;

    /// <summary>The roots of the mods the worn pieces' models are drawn from.</summary>
    private static List<string> WornModRoots(WornState worn, Inputs inputs)
        => worn.Items.Where(w => !w.Glasses && w.ModelGamePath != null
                                 && ShaderUpgradePlan.Classify(w.ModelGamePath, w.ModelResolved, worn.ModsRoot,
                                                               inputs.ManagedRoot, inputs.IsProteusPack)
                                    == ShaderUpgradePlan.Source.Mod)
                     .Select(w => HatCompatService.InMods(ShaderUpgradePlan.StripPenumbraPrefix(w.ModelResolved!), worn.ModsRoot,
                                                          out var root, out _) ? root : null)
                     .Where(r => r != null).Select(r => r!)
                     .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>What one stage did, and how it publishes once the mods are reloaded and the change brought on.</summary>
    private sealed record StageRun(StageResult Result, Action<Brought> Publish);

    /// <returns>What is left to do once the walk no longer counts as busy; null for nothing.</returns>
    private Action? Run(RunKind kind, bool decline)
    {
        if (stopped) return null;
        // Decision 14: each stage obeys its own switch; Gear variants' reconcile and counter run only with its step.
        var stages = StagesFor(kind, SwitchedOn);
        bool gearStep = stages.HasFlag(Stages.Gear), biboStep = stages.HasFlag(Stages.OldBibo), showStep = stages.HasFlag(Stages.Show);
        if (stages == Stages.None) return null;
        if (gearStep) Io?.Count(IoCounters.GearVariantsRuns);
        if (biboStep) Io?.Count(IoCounters.OldBiboSkinRuns);
        if (showStep) Io?.Count(IoCounters.ShowAccessoriesRuns);
        var worn = ReadWorn();
        // A button pressed mid-redraw (or before Penumbra is up) waits for the character rather than doing nothing.
        for (int tries = 0; worn == null && kind != RunKind.Repoint && tries < BlanksBeforeNone && !stopped; tries++)
        {
            Thread.Sleep(ShaderUpgradePlan.SignalFor(ShaderUpgradePlan.Signal.BlankRetry));
            worn = ReadWorn();
        }
        if (worn == null || stopped)
        {
            if (kind is RunKind.RepointNow or RunKind.UndoWorn)
                current = current with { LastRun = new RunInfo(KindName(kind), 0, 0, 0, 0, 0, false, false, DateTime.UtcNow,
                                                               Strings.Settings.GearVariantsWaiting) };
            else if (kind is RunKind.OldBiboFixNow or RunKind.OldBiboUndoWorn)
                oldBibo = oldBibo with { LastRun = new RunInfo(KindName(kind), 0, 0, 0, 0, 0, false, false, DateTime.UtcNow,
                                                               Strings.Settings.OldBiboSkinWaiting) };
            else if (kind != RunKind.Repoint)
                UpdateShow(v => v with { LastRun = new ShowRunInfo(KindName(kind), AtUtc: DateTime.UtcNow, Message: Strings.Settings.GearVariantsWaiting) });
            return null;
        }

        // Penumbra's metadata, as it was before this walk wrote anything: fetched once, by the first stage that asks.
        var meta = new Lazy<string?>(() => OnFramework(penumbra.GetPlayerMetaManipulations, "meta"));
        var runs = new List<StageRun>();
        if (gearStep && GearStep(kind, worn, decline, meta) is { } gear) runs.Add(gear);
        if (stopped) return null;
        // The other stages, on the same worn read.
        if (biboStep) runs.Add(OldBiboStep(kind, worn, decline));
        if (stopped) return null;
        ShowAccessories.ShowAccessoriesStage.Outcome? shown = null;
        if (showStep)
        {
            shown = ShowStep(kind, worn, decline, meta);
            runs.Add(new StageRun(ShowResult(kind, shown), b => PublishShow(kind, shown, b)));
        }
        if (stopped) return null;

        var steps = new RevealSteps(this, worn.ModNames);
        var brought = WalkReveal.BringOn(PlanReload(runs.Select(x => x.Result).ToList()), shown?.Taken, button: kind != RunKind.Repoint, steps);
        foreach (var x in runs) x.Publish(brought);
        // The run just published says whether an overlay is to move.
        var undo = show.LastRun;
        return kind == RunKind.ShowUndoWorn && undo is { Rehost: "running" } ? () => Rehost(undo, steps.RedrawsBefore) : null;
    }

    /// <summary>
    /// Gear variants' step: reconcile the worn mods, then copy what is missing (or undo). Null when it was stopped.
    /// </summary>
    private StageRun? GearStep(RunKind kind, WornState worn, bool decline, Lazy<string?> meta)
    {
        var inputs = InputsFor(worn.ModsRoot);
        var roots = WornModRoots(worn, inputs);
        // Mods whose manifest the reconcile changed (entries for a folder no longer shipped taken out): reloaded with the
        // rest, or Penumbra keeps the old entries in memory — and could save them back.
        var reconciled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int forgotten = 0;   // replaced entries of the WORN pieces only, counted as kept by an undo
        foreach (var root in roots)
        {
            if (stopped) return null;
            try
            {
                var rc = VariantRepointWriter.Reconcile(root);
                if (rc.ManifestChanged) reconciled.Add(root);
                forgotten += worn.Items.Where(w => ModRootOfWorn(w, worn.ModsRoot) is { } r
                                                    && string.Equals(r, root, StringComparison.OrdinalIgnoreCase))
                                       .Select(w => w.Item).Distinct().Sum(rc.ForgottenOf);
                if (rc.ManifestChanged || rc.Replanned || rc.Dropped > 0 || rc.Forgotten > 0)
                    log.Information("[Proteus] gear variants: {0} — {1} entr(y/ies) forgotten as replaced, {2} removed by "
                                  + "someone (declined){3}{4}", Path.GetFileName(root), rc.Forgotten, rc.Dropped,
                                    rc.Replanned ? ", the author's update is planned afresh" : "",
                                    rc.ManifestChanged ? ", entries for a folder it no longer ships taken out" : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or System.Text.Json.JsonException or PenumbraModMeta.LegacyFolderException)
            {
                // The manifest may already be changed (the record write after it failed): reload it anyway, harmless if not.
                reconciled.Add(root);
                log.Warning("[Proteus] gear variants: could not reconcile {0} — {1}", Path.GetFileName(root), ex.Message);
            }
        }

        if (kind == RunKind.UndoWorn) return RunUndo(worn, inputs, decline, reconciled, forgotten);
        if (kind == RunKind.RepointNow)
            foreach (var root in roots)
                VariantRepointWriter.ClearDeclines(root, worn.Items.Select(w => w.Item));

        var (candidates, left) = Candidates(worn.Items, inputs);
        Dictionary<PenumbraMetaImc.Key, ImcEntry>? effective = null;
        IReadOnlyDictionary<string, string?> resolved = new Dictionary<string, string?>();
        if (candidates.Count > 0)
        {
            effective = PenumbraMetaImc.Parse(meta.Value);
            if (effective != null)
            {
                var requests = ResolveRequests(candidates, effective);
                if (requests.Count > 0)
                {
                    var r = OnFramework(() => penumbra.ResolvePlayerPaths(requests), "resolve");
                    if (r == null) effective = null;   // could not tell what the variants load: write nothing
                    else resolved = r;
                }
            }
        }
        HashSet<string> pending;
        lock (refreshPending) pending = new HashSet<string>(refreshPending, StringComparer.OrdinalIgnoreCase);
        var plan = Build(candidates, effective, resolved, pending, inputs, left);

        var changed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in plan.PerMod)
        {
            if (stopped || (kind == RunKind.Repoint && !GearOn)) break;
            var outcome = VariantRepointWriter.Apply(mod.ModRoot, mod.Items,
                () => !stopped && (kind != RunKind.Repoint || GearOn));
            foreach (var (item, reason) in outcome.Left)
                left.Add(new Left(Path.GetFileName(mod.ModRoot), item.Label, reason));
            foreach (var (item, folders, variants, copies) in outcome.Written)
                log.Information("[Proteus] gear variants: copied {0} material path(s) of {1} in {2} from v{3:D4} to {4} "
                              + "(variants {5})", copies, item.Label, Path.GetFileName(mod.ModRoot),
                                mod.Items.First(i => i.Item == item).Folder,
                                string.Join(", ", folders.Select(f => $"v{f:D4}")), string.Join(", ", variants));
            if (outcome.ChangedAny) changed[mod.ModRoot] = outcome.Written.Sum(x => x.Folders.Count);
        }
        if (stopped) return null;

        return new StageRun(GearResult(kind, config.AutoRedraw, changed, reconciled, GearChat), b =>
        {
            if (changed.Count > 0 && !b.Redrew) awaitingRedraw = true;
            Publish(worn, inputs, effective, left, new RunInfo(KindName(kind), changed.Count, changed.Values.Sum(), 0, 0, 0,
                                                               b.Reloaded, b.Redrew, DateTime.UtcNow));
        });
    }

    private static string GearChat(int count, string mod) => string.Format(Strings.Settings.GearVariantsChatFmt, count, mod);
    private static string OldBiboChat(int count, string mod) => string.Format(Strings.Settings.OldBiboSkinChatFmt, count, mod);

    // ── the old Bibo skin stage ─────────────────────────────────────────────

    private OldBiboSkin.OldBiboSkinStage.Inputs OldBiboInputs(WornState worn)
        => new(worn.ModsRoot, compositor.ManagedModFolder, ShaderUpgradePlan.IsProteusPack, worn.Map,
               worn.Items.Select(w => new OldBiboSkin.OldBiboSkinStage.WornSlot(w.ModelGamePath, w.ModelResolved,
                                                                                w.Item.SetTag, w.Item.Suffix, w.Glasses))
                         .ToList());

    /// <summary>The stage's judging run; its own switch only, mid-run included (decision 14).</summary>
    private OldBiboSkin.OldBiboSkinStage.Outcome OldBiboStageRun(RunKind kind, WornState worn)
    {
        try
        {
            return oldBiboStage.Run(OldBiboInputs(worn), () => !stopped && (kind != RunKind.Repoint || BiboOn),
                                    fixNow: kind == RunKind.OldBiboFixNow);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Proteus] old Bibo skin: the stage failed");
            return new OldBiboSkin.OldBiboSkinStage.Outcome(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), [], [],
                                                            Message: ex.Message);
        }
    }

    /// <summary>The old Bibo skin stage's run or undo.</summary>
    private StageRun OldBiboStep(RunKind kind, WornState worn, bool decline)
    {
        OldBiboSkin.OldBiboSkinStage.Outcome outcome;
        if (kind == RunKind.OldBiboUndoWorn)
        {
            try { outcome = oldBiboStage.Undo(OldBiboInputs(worn), decline, () => !stopped); }
            catch (Exception ex)
            {
                log.Error(ex, "[Proteus] old Bibo skin: undo failed");
                outcome = new OldBiboSkin.OldBiboSkinStage.Outcome(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                                                                   [], [], Message: ex.Message);
            }
            log.Information("[Proteus] old Bibo skin: undo for what is worn — {0} restored, {1} kept as changed since, "
                          + "{2} refused", outcome.Restored, outcome.Kept, outcome.Refused);
            // What is worn now, after the undo: judged afresh on the next walk, listed from the records meanwhile.
            outcome = outcome with { Renamed = [] };
        }
        else outcome = OldBiboStageRun(kind, worn);
        return new StageRun(OldBiboResult(kind, config.AutoRedraw, outcome.Changed, OldBiboChat),
                            b => PublishOldBibo(kind, outcome, b.Reloaded, b.Redrew));
    }

    private void PublishOldBibo(RunKind kind, OldBiboSkin.OldBiboSkinStage.Outcome outcome, bool reloaded, bool redrew)
    {
        if (outcome.Changed.Count > 0 && !redrew) oldBiboAwaitingRedraw = true;
        var run = new RunInfo(KindName(kind), outcome.Changed.Count, outcome.Changed.Values.Sum(), outcome.Restored,
                              outcome.Kept, outcome.Refused, reloaded, redrew, DateTime.UtcNow, outcome.Message,
                              NothingRecorded: kind == RunKind.OldBiboUndoWorn && outcome.NothingRecorded);
        oldBibo = new OldBiboView(Renamed: outcome.Renamed, Left: outcome.Left.Distinct().ToList(), LastRun: run);
    }

    /// <param name="forgotten">Entries the reconcile just forgot as replaced by someone: kept, and counted so.</param>
    private StageRun? RunUndo(WornState worn, Inputs inputs, bool decline, ISet<string> reconciled, int forgotten)
    {
        // Copies forgotten as repointed are released and counted as kept by UndoItem itself.
        int removed = 0, kept = 0, refused = 0;
        bool anyRecorded = false;
        var messages = new List<string>();
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in worn.Items)
        {
            if (stopped) return null;
            if (w.Glasses || w.ModelResolved == null
                || !HatCompatService.InMods(ShaderUpgradePlan.StripPenumbraPrefix(w.ModelResolved), worn.ModsRoot,
                                            out var root, out _))
                continue;
            switch (VariantRepointWriter.UndoItem(root, w.Item, decline, out var r, out var k, out var why))
            {
                case VariantRepointWriter.Undone.Removed:
                    anyRecorded = true;
                    removed += r;
                    kept += k;
                    if (r > 0) changed.Add(root);
                    break;
                case VariantRepointWriter.Undone.Failed:
                    anyRecorded = true;
                    refused++;
                    messages.Add(why);
                    log.Warning("[Proteus] gear variants: undo of {0} in {1} failed — {2}", w.Item.Label,
                                Path.GetFileName(root), why);
                    break;
            }
        }
        if (stopped) return null;
        log.Information("[Proteus] gear variants: undo for what is worn — {0} removed, {1} kept as changed since, {2} refused",
                        removed, kept, refused);
        return new StageRun(
            GearResult(RunKind.UndoWorn, config.AutoRedraw, changed.ToDictionary(c => c, _ => 1, StringComparer.OrdinalIgnoreCase), reconciled),
            b => Publish(worn, inputs, null, Candidates(worn.Items, inputs).Left,
                new RunInfo(KindName(RunKind.UndoWorn), changed.Count, 0, removed, kept, refused, b.Reloaded, b.Redrew,
                            DateTime.UtcNow, string.Join(" ", messages.Distinct()), NothingRecorded: !anyRecorded)));
    }

    // ── bringing a walk's changes on ────────────────────────────────────────

    /// <summary>The game's side of <see cref="WalkReveal"/>; called from a run's worker.</summary>
    private sealed class RevealSteps(VariantRepointWatcher w, Dictionary<string, string> names) : WalkReveal.ISteps
    {
        public bool Stopped => w.stopped;
        public long NowMs => Environment.TickCount64;
        public void Sleep(int ms) => Thread.Sleep(ms);

        /// <summary>How many redraws had landed when ours was asked for: the next one is ours.</summary>
        internal long RedrawsBefore { get; private set; }

        private void Redraw(string cause)
        {
            RedrawsBefore = Interlocked.Read(ref w.redraws);
            w.compositor.RedrawForChangedModel(cause);
        }

        // Each hop looks again: the plugin may have unloaded while it was queued.
        public bool Reload(IReadOnlyList<RootReload> roots, string? redrawCause) => w.OnFramework(() =>
        {
            if (w.stopped) return false;
            bool ok = w.ReloadMods(roots, names);
            if (redrawCause != null) Redraw(redrawCause);
            return ok;
        }, "reload");

        public string? MetaBlob() => w.OnFramework(w.penumbra.GetPlayerMetaManipulations, "meta");

        public bool ReloadInPlace()
        {
            if (!w.OnFramework(() =>
                {
                    if (w.stopped) return false;
                    return w.compositor.ReloadGearInPlace(ShowLabel, InPlaceEchoMs);
                }, "reveal")) return false;
            // The next walk sees whether the piece loaded; a redraw would bring that walk by itself.
            w.Request(ShaderUpgradePlan.Signal.Redraw);
            return true;
        }

        public void Redraw() => w.OnFramework(() =>
        {
            if (w.stopped) return false;
            Redraw(ShowLabel);
            return true;
        }, "reveal");
    }

    /// <summary>How long our own in-place reload's echo is ignored: a change of gear right after it must be seen.</summary>
    private const int InPlaceEchoMs = 250;

    /// <summary>
    /// Reload each changed mod (marked as our own edit) and say so in chat once per mod, stage and session. Framework thread.
    /// </summary>
    private bool ReloadMods(IReadOnlyList<RootReload> roots, Dictionary<string, string> names)
    {
        bool reloaded = true;
        foreach (var root in roots)
        {
            var dir = Path.GetFileName(root.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            compositor.ExpectOwnModEdit(dir, root.Owner);
            reloaded &= penumbra.ReloadModDirectory(dir) == PenumbraApiEc.Success;
            if (root.JoinsRefreshPending)
                lock (refreshPending) refreshPending.Add(ShaderUpgradePlan.NormalPath(root.Root));
            foreach (var (stage, count) in root.Chats)
                if (ShaderUpgradePlan.ShouldAnnounce(AnnouncedBy(stage.Label), dir))
                    Announce(stage.ChatLine!(count, names.TryGetValue(dir, out var name) ? name : dir));
        }
        return reloaded;
    }

    private HashSet<string> AnnouncedBy(string label)
        => label == ShowLabel ? showAnnounced : label == "old Bibo skin" ? oldBiboAnnounced : announced;

    private void Announce(string text)
    {
        try { Plugin.ChatGui.Print(new Dalamud.Game.Text.SeStringHandling.SeStringBuilder().AddUiForeground(text, 45).Build()); }
        catch (Exception ex) { log.Warning(ex, "[Proteus] gear variants: could not announce in chat"); }
    }

    // ── the show accessories stage ──────────────────────────────────────────

    /// <summary>The stage's reads of the game; the table never changes while the game runs.</summary>
    private sealed class ShowIo(CompositorService compositor, Func<string, byte[]?> readGameFile) : ShowAccessories.ShowAccessoriesStage.IIo
    {
        private byte[]? table;
        public byte[]? GameTable() => table ??= readGameFile(EqpVisibility.VanillaEqpPath);
        public IReadOnlyDictionary<string, bool?> Held() => CompositorService.HeldSlots(compositor.ReadAccessoryHolders());
    }

    private ShowAccessories.ShowAccessoriesStage.Inputs ShowInputs(WornState worn, Lazy<string?> meta)
    {
        var items = worn.Items.Where(w => !w.Glasses).ToList();
        int SetOf(string suffix) => items.FirstOrDefault(w => w.Item.Suffix == suffix)?.Item.SetId ?? 0;
        var top = items.FirstOrDefault(w => w.Item.Suffix == "top");
        return new(worn.ModsRoot, compositor.ManagedModFolder, ShaderUpgradePlan.IsProteusPack,
                   top == null ? null : new(top.Item.SetId, top.Item.Label, top.ModelGamePath, top.ModelResolved),
                   SetOf("met"), SetOf("glv"),
                   items.Where(w => w.ModelGamePath != null).Select(w => w.Item.Suffix).ToHashSet(StringComparer.OrdinalIgnoreCase),
                   () => meta.Value);
    }

    private ShowAccessories.ShowAccessoriesStage.Outcome ShowStep(RunKind kind, WornState worn, bool decline, Lazy<string?> meta)
    {
        try
        {
            return kind == RunKind.ShowUndoWorn
                ? showStage.Undo(ShowInputs(worn, meta), decline, () => !stopped)
                : showStage.Run(ShowInputs(worn, meta), () => !stopped && (kind != RunKind.Repoint || ShowOn),
                                showNow: kind == RunKind.ShowNow, autoRedraw: config.AutoRedraw);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Proteus] show accessories: the stage failed");
            return ShowAccessories.ShowAccessoriesStage.Outcome.Nothing(ex.Message);
        }
    }

    private static StageResult ShowResult(RunKind kind, ShowAccessories.ShowAccessoriesStage.Outcome outcome)
        => new(ShowLabel, outcome.Changed, outcome.Wants,
               ChatLine: kind == RunKind.ShowUndoWorn ? null : (_, mod) => string.Format(Strings.Settings.ShowAccessoriesChatFmt, mod),
               YieldsToReconcile: true);

    private void PublishShow(RunKind kind, ShowAccessories.ShowAccessoriesStage.Outcome o, Brought b)
    {
        bool undo = kind == RunKind.ShowUndoWorn;
        var run = new ShowRunInfo(KindName(kind), o.Changed.Count, undo ? 0 : o.Changed.Values.Sum(), o.Restored, o.Kept, o.Refused,
                                  b.Reloaded, b.Revealed, b.EntrySeen,
                                  undo && o.HidesDrawn && b.Redrew && compositor.SecondSkinActive ? "running" : "none",
                                  undo && o.NothingRecorded, DateTime.UtcNow, o.Message);
        // A redraw loads what was waiting; a walk after it, where there is one, says if something still isn't there.
        UpdateShow(v => new ShowView(AwaitingLoad: b.Redrew ? [] : o.AwaitingLoad, Shown: o.Shown, Left: o.Left,
                                     StillHidden: o.StillHidden, LastRun: ShowRunInfo.After(v.LastRun, run)));
    }

    /// <summary>
    /// After an undo hid a slot an overlay may be drawn on: once the redraw has unloaded the piece, composite afresh so the
    /// overlay takes another slot. Runs with the walk no longer busy.
    /// </summary>
    private void Rehost(ShowRunInfo undo, long redrawsBefore)
    {
        var result = WalkReveal.Rehost(
            landed: () => Interlocked.Read(ref redraws) != redrawsBefore,
            rehost: () => compositor.RehostAfterAccessoriesHidden(TimeSpan.FromSeconds(60), stop.Token).GetAwaiter().GetResult(),
            new RevealSteps(this, []));
        if (result == null) return;
        UpdateShow(v => v.Rehosted(undo, result));
        if (result != "done") log.Warning("[Proteus] show accessories: the overlay had not moved to another slot in time; it returns at the next redraw");
    }

    private void Publish(WornState worn, Inputs inputs, IReadOnlyDictionary<PenumbraMetaImc.Key, ImcEntry>? effective,
                         List<Left> left, RunInfo run)
    {
        var wornList = new List<WornEntry>();
        var repointed = new List<RepointedEntry>();
        foreach (var w in worn.Items)
        {
            if (w.Glasses) continue;
            string? modDir = null, root = null;
            if (w.ModelResolved != null
                && ShaderUpgradePlan.Classify(w.ModelGamePath ?? "", w.ModelResolved, worn.ModsRoot, inputs.ManagedRoot,
                                              inputs.IsProteusPack) == ShaderUpgradePlan.Source.Mod
                && HatCompatService.InMods(ShaderUpgradePlan.StripPenumbraPrefix(w.ModelResolved), worn.ModsRoot,
                                           out var r, out _))
            {
                root = r;
                modDir = Path.GetFileName(r);
            }
            int? materialId = null;
            var vanilla = ImcEntrySource.GameEntries(readGameFile, w.Item.SetTag, w.Item.SlotLabel);
            int FolderOf(int v)
                => effective != null
                   && effective.TryGetValue(new PenumbraMetaImc.Key(w.Item.Kind, w.Item.SetId, w.Item.SlotLabel, v), out var e)
                    ? e.MaterialId : vanilla![v].MaterialId;
            if (vanilla != null) materialId = FolderOf(w.Variant >= 1 && w.Variant < vanilla.Length ? w.Variant : 0);
            wornList.Add(new WornEntry(modDir, w.Item.Label, w.Variant, materialId,
                                       w.LoadedFolder is { } f ? $"v{f:D4}" : null));
            if (root != null && VariantRepointWriter.ReadRecord(root)?.Find(w.Item) is { } rec
                && (rec.Redirects.Count > 0 || rec.Variants.Count > 0))
            {
                var folders = rec.Redirects.Select(x => x.Folder).Distinct().Order().ToList();
                var fixedVariants = vanilla == null ? []
                    : Enumerable.Range(0, vanilla.Length).Where(v => folders.Contains(FolderOf(v))).ToList();
                repointed.Add(new RepointedEntry(modDir!, w.Item.Label, rec.MaterialId, folders, fixedVariants,
                                                 rec.Variants.Select(v => v.Variant).Order().ToList()));
            }
        }
        current = new View(
            Waiting: "none", AwaitingRedraw: awaitingRedraw, Worn: wornList, Repointed: repointed,
            Left: left.Select(l => new LeftEntry(l.ModDir, l.Item, ReasonName(l.Reason))).Distinct().ToList(),
            LastRun: run);
    }

    // ── harness and settings ────────────────────────────────────────────────

    /// <summary>Switch the setting, as the checkbox does.</summary>
    internal void SetEnabled(bool enabled)
    {
        lock (config.Gate) config.AutoRepointVariants = enabled;
        config.Save();
    }

    /// <summary>Switch "Show necklaces and bracelets", as its checkbox does.</summary>
    internal void SetShowAccessoriesEnabled(bool enabled)
    {
        lock (config.Gate) config.AutoShowAccessories = enabled;
        config.Save();
    }

    /// <summary>Switch the old Bibo skin setting, as its checkbox does.</summary>
    internal void SetOldBiboSkinEnabled(bool enabled)
    {
        lock (config.Gate) config.AutoOldBiboSkin = enabled;
        config.Save();
    }
}
