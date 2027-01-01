using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CheapLoc;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Proteus.Interop;
using Proteus.Localization;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using Worn = Proteus.Services.AutoRefitDecisions.Worn;

namespace Proteus.Services;

/// <summary>
/// Refits chest, legs, hands and feet gear onto the collection's preferred body as it is put on — the Studio's Body size
/// tool, run unattended.
/// <para/>
/// When a slot starts drawing a different piece, this works out which installed body (or the game's own) and which
/// size the piece was made on, refits it — and the other parts of the body it reaches — onto the sizes chosen for the
/// collection in Settings, saves the refit into the piece's own mod as the panel would, and switches it on. Chat says so
/// when it starts and when it is done, or why it left the piece alone.
/// <para/>
/// Only the change of piece acts. A different OPTION of the same mod (the author's own sizes, the refit group's
/// "Original") is the player choosing, and is never overridden; and the first look after loading, after switching
/// the feature on, or after a collection change only takes note of what is worn, so logging in refits nothing.
/// <para/>
/// Every file read and every refit runs on a worker; Penumbra IPC and the character are touched on the framework thread,
/// in short hops. One refit runs at a time.
/// </summary>
public sealed partial class AutoRefitWatcher : IDisposable
{
    /// <summary>Glamourer signals an equip before the new model has loaded; a walk sooner finds the old one.</summary>
    private const int EquipSettleMs = 750;

    /// <summary>A redraw comes in bursts; one walk once they go quiet.</summary>
    private const int RedrawDebounceMs = 250;

    /// <summary>A walk that caught the character mid-rebuild tries again this soon.</summary>
    private const int BlankRetryMs = 500;

    /// <summary>How long a piece this watcher just switched on is left alone, whatever a walk makes of it.</summary>
    private const int OwnChangeQuietMs = 5000;

    // The redraw hold a batch takes (see RedrawHold): renewed at every job, let go when the queue drains.
    private const int HoldLeaseMs = 30_000;
    private const int HoldCapMs = 120_000;
    private const int ReleaseGraceMs = 1500;
    // How long a draining batch waits for the evaluations its own option switches started.
    private const int DrainWaitMs = 3000;

    /// <summary>Mods arrive and go in bursts (an import, a folder move): the index is re-read once they stop.</summary>
    private const int IndexDebounceMs = 2000;

    /// <summary>How long to wait for a mod made for the game's own gear to be registered and switched on.</summary>
    private const int MadeModTimeoutMs = 15_000;

    /// <summary>
    /// Bodies the ranking may keep cached between refits — see <see cref="BodySizeMatch.ForgetCandidatesBeyond"/>. High
    /// enough to hold every part of one large pack (Neolithe's chests alone are 114): a cache cleared after every refit
    /// made each change of gear read the whole pack again, which is what froze the game.
    /// </summary>
    private const int CachedBodiesKept = 400;

    private readonly CompositorService compositor;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly UVRemapService uvRemap;
    private readonly Func<string, byte[]?> readGameFile;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly RefitModService refitMods;

    /// <summary>The installed body mods, for the settings and for every refit.</summary>
    internal BodyModIndex Index { get; } = new();

    private volatile bool disposed;
    private bool wasEnabled;

    /// <summary>When the next walk of the character is due, as a tick count, or zero for none.</summary>
    private long walkDueAt;

    /// <summary>When the body-mod index is next re-read: only when someone needs it while auto refit is off.</summary>
    private readonly BodyIndexSchedule indexSchedule = new();
    private int indexing;
    private int deferralLogged;

    /// <summary>Counts index refreshes and deferrals for the idle I/O summary; null counts nothing.</summary>
    public IoCounters? Io { get; set; }

    /// <summary>What each slot drew at the last walk; null before the first, which only takes note. Framework thread.</summary>
    private Dictionary<string, Worn>? lastSeen;

    /// <summary>Slots first seen behind a Studio live preview, by game path (<see cref="AutoRefitDecisions.PreviewStep"/>).
    /// Framework thread.</summary>
    private Dictionary<string, string> unseenBehindPreview = new(StringComparer.Ordinal);

    /// <summary>The collection <see cref="lastSeen"/> was taken in: another one is another character's look.</summary>
    private Guid? seenIn;

    /// <summary>The next walk queues every slot, changed or not — "Refit what I'm wearing now".</summary>
    private volatile bool forceAll;

    private int blanks;

    /// <summary>Pieces this watcher switched on itself, by slot and game path, until the tick count given.</summary>
    private readonly ConcurrentDictionary<string, long> ours = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bodies already told missing, by collection and folder, so a session of equips says each once.</summary>
    private readonly ConcurrentDictionary<string, byte> toldMissing = new(StringComparer.Ordinal);

    /// <summary>Pieces whose failure has already been put in chat this session; another failure of one goes to the log.</summary>
    private readonly ConcurrentDictionary<string, byte> toldFailed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What garments were read as, on disk — see <see cref="DetectionCache"/>.</summary>
    private readonly DetectionCache detections;

    /// <summary>
    /// The pieces refitted (or switched back to a refit) since the queue last ran dry, with the body they now fit. Said
    /// in ONE chat line when it does: a design changing four slots used to print eight. Guarded by <see cref="queueGate"/>.
    /// </summary>
    private readonly List<(string Item, string Body)> finished = [];

    private readonly object queueGate = new();
    private readonly Dictionary<string, Request> queue = new(StringComparer.Ordinal);

    // This batch's switch-ons, under queueGate: the mods it switched (whose evaluations a drain waits for) and the
    // pieces whose quiet runs on past the release (see AutoRefitDecisions.QuietUntil).
    private readonly HashSet<string> batchSwitchedDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> batchOurs = new(StringComparer.OrdinalIgnoreCase);
    private Task? runner;
    private CancellationTokenSource? running;
    private string? runningSlot;

    /// <summary>The mod the running refit is for, by folder; guarded by <see cref="queueGate"/> like the slot.</summary>
    private string? runningModDir;

    /// <summary>The racial deformer, read once.</summary>
    private XivLiveMesh.PbdFile? pbd;
    private bool pbdTried;
    private Func<int, int, string?>? itemNames;

    /// <summary>What the settings show under the feature: the last thing it did, and whether it is working now.</summary>
    public sealed record View(string Message = "", bool Failed = false, bool Busy = false);

    private volatile View current = new();
    public View Current => current;

    /// <summary>Everything that can still make auto refit write, read without taking part in it.</summary>
    /// <param name="Running">A runner is alive: refitting, or draining its batch.</param>
    /// <param name="Queued">Requests waiting for the runner.</param>
    /// <param name="WalkDue">A walk is scheduled and can run (auto refit on, not disposed); a walk left scheduled while
    /// auto refit is off never runs, so it does not count.</param>
    /// <param name="Undoing">An undo is running.</param>
    internal readonly record struct ActivitySnapshot(bool Running, int Queued, bool WalkDue, bool Undoing);

    /// <summary>A read-only look at the watcher's pending work, for the QA harness's "auto refit is quiet".</summary>
    internal ActivitySnapshot Activity()
    {
        bool runningNow;
        int queued;
        lock (queueGate)
        {
            runningNow = runner != null;
            queued = queue.Count;
        }
        return new ActivitySnapshot(runningNow, queued, WalkCounts(Interlocked.Read(ref walkDueAt), Enabled, disposed), Undoing);
    }

    /// <summary>
    /// Whether a scheduled walk counts as pending work: only one that can run. <see cref="OnFrameworkUpdate"/> returns
    /// before it looks at the schedule while auto refit is off, so a walk left scheduled then would never run, and
    /// turning auto refit back on schedules a fresh one.
    /// </summary>
    internal static bool WalkCounts(long walkDueAt, bool enabled, bool disposed) => walkDueAt != 0 && enabled && !disposed;

    /// <param name="Collection">The collection the piece was put on in — where the refit is switched on.</param>
    /// <param name="Resolved">The file the game draws, or null for the game's own gear.</param>
    /// <param name="ModRoot">The mod supplying it, or null for the game's own gear.</param>
    /// <param name="Forced">Asked for with "Refit what I'm wearing now": the player's earlier choice of another size is
    /// overridden, since they asked for exactly that.</param>
    /// <param name="Beside">For an accessory, shoe or glove: the chest and legs pieces worn with it at the walk, as they
    /// were drawn then — never resolved again, which would find their refits once their own jobs switched them on.</param>
    /// <param name="Chosen">For an accessory: the body and sizes chosen at the walk, which key its cover reading — read
    /// before anything is gathered, so jewellery read before costs no hop to the framework thread.</param>
    /// <param name="Walked">The piece as the walk saw it, when its job found another file of the mod drawn by the time
    /// it started and works on that instead: an accessory beside it looks its outcome up by what the walk saw.</param>
    /// <param name="ModSettings">The settings of the mod drawing it, as the walk saw them — for the log, should the piece
    /// be drawn from elsewhere by the time its job starts.</param>
    /// <param name="Remake">A forced remake of a worn own refit (#122): the author's file is in <paramref name="Worn"/>,
    /// the refit it replaces here; null otherwise.</param>
    /// <param name="Untraced">A forced look at a worn size that cannot be remade: <paramref name="Worn"/> is that size
    /// itself, and another of its group may be switched on for it; null otherwise.</param>
    /// <param name="AskedAt">When it was asked for: a size picked in the Studio since is left (see
    /// <see cref="LeaveAsChosen"/>).</param>
    /// <param name="LegsNone">The legs are set to None: an accessory covering nothing else is left without a word.</param>
    /// <param name="BodyPaths">The body pieces the walk saw, by slot (see <see cref="LookAtNone"/>).</param>
    private sealed record Request(string Slot, Worn Worn, string? Resolved, string? ModRoot, Guid Collection,
                                 bool Forced = false, IReadOnlyDictionary<string, Beside>? Beside = null,
                                 AutoRefitTargets.AccessoryChosen? Chosen = null, Worn? Walked = null,
                                 PenumbraBridge.ModSettingsSnapshot? ModSettings = null,
                                 AutoRefitDecisions.Remake? Remake = null, Untraced? Untraced = null,
                                 long AskedAt = 0, bool LegsNone = false,
                                 IReadOnlyDictionary<string, string>? BodyPaths = null);

    /// <summary>A chest or legs piece worn beside an accessory at the walk: what it is, the file drawn and its mod.</summary>
    private sealed record Beside(Worn Worn, string? Resolved, string? ModRoot);

    /// <summary>
    /// What each body piece's own refit came to since the queue last ran dry, by <see cref="OutcomeKey"/> — what an
    /// accessory worn over it is sized by (see <see cref="AccessoryCover.FromBeneath"/>). Cleared when the queue runs dry
    /// and with everything queued (<see cref="CancelAll"/>): an outcome from an earlier batch may since have been
    /// switched away from.
    /// </summary>
    private readonly ConcurrentDictionary<string, PieceOutcome> outcomes = new(StringComparer.Ordinal);

    /// <summary>The author's own size switched on as the size chosen: made on that very size.</summary>
    private static AutoRefitDecisions.Pick OnTarget(BodyModIndex.Entry targetMod, BodyOption target)
        => new(targetMod.Dir, target, Confidence.Exact, false);

    /// <summary>A body piece as <see cref="outcomes"/> knows it: its slot, what it is, and the file it was drawn from.</summary>
    internal static string OutcomeKey(string slot, Worn worn) => slot + "|" + worn.Key + "|" + RefitCore.Normal(worn.Rel ?? "");

    /// <summary>Note what a body piece's refit came to, for an accessory, shoe or glove worn over it. Accessories note
    /// nothing.</summary>
    /// <param name="file">The file it is drawn from now, in its mod; null when not known.</param>
    private void Outcome(Request r, bool onTarget, AutoRefitDecisions.Pick? source, string? file = null)
    {
        if (AutoRefitDecisions.IsAccessory(r.Slot)) return;
        foreach (string key in OutcomeKeys(r.Slot, r.Worn, r.Walked)) outcomes[key] = new PieceOutcome(onTarget, source, file);
    }

    /// <summary>The keys a body piece's outcome is noted under: the file worked on, and the one the walk saw when that
    /// was another (see <see cref="Request.Walked"/>).</summary>
    internal static List<string> OutcomeKeys(string slot, Worn worn, Worn? walked)
    {
        var keys = new List<string> { OutcomeKey(slot, worn) };
        if (walked is { } w && OutcomeKey(slot, w) is var first && first != keys[0]) keys.Add(first);
        return keys;
    }

    /// <summary>The file a refit option of <paramref name="group"/> was saved as, by its record; null when none says.</summary>
    private static string? RecordedFile(string root, string group, string option, string gamePath)
        => RecordedEntry(root, group, option, gamePath)?.File;

    /// <summary>
    /// Whether a refit was made from <paramref name="garment"/>, the author's file worn now (#122): true when either is
    /// unknown or they match; otherwise only when not forced — an unforced refit is put back as today (ND-5).
    /// </summary>
    internal static bool SameGarment(BodyRetargetWriter.Entry? e, string? garment, bool forced)
        => e?.GarmentRel == null || garment == null
           || RefitCore.Normal(e.GarmentRel) == RefitCore.Normal(garment) || !forced;

    /// <summary>Proteus's config folder: where the brush's backups of a remade refit go.</summary>
    private readonly string dataDir;

    /// <summary>The design binding: a design restore holds mods with temporary settings, which a refit must change too.</summary>
    private readonly DesignBindingService designs;

    public AutoRefitWatcher(CompositorService compositor, PenumbraBridge penumbra, GlamourerBridge glamourer,
                            DesignBindingService designs, UVRemapService uvRemap, Func<string, byte[]?> readGameFile,
                            Configuration config, IPluginLog log, string dataDir)
    {
        this.dataDir = dataDir;
        detections = new DetectionCache(Path.Combine(dataDir, "autorefit-garments.json"), log);
        this.compositor = compositor;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.designs = designs;
        this.uvRemap = uvRemap;
        this.readGameFile = readGameFile;
        this.config = config;
        this.log = log;
        refitMods = new RefitModService(penumbra, compositor, log, ownedByAutoRefit: true);

        glamourer.LocalPlayerEquipmentChanged += OnEquipmentChanged;
        glamourer.LocalPlayerStateChanged += OnEquipmentChanged;
        penumbra.LocalPlayerRedrawn += OnRedrawn;
        penumbra.PlayerCollectionChanged += OnCollectionChanged;
        penumbra.ModAdded += OnModsChanged;
        penumbra.ModDeleted += OnModsChanged;
        penumbra.ModSettingChanged += OnModSettingChanged;
        penumbra.PenumbraReady += RequestIndexSoon;

        RequestIndexSoon();
        Plugin.Framework.Update += OnFrameworkUpdate;
    }

    public void Dispose()
    {
        disposed = true;
        Plugin.Framework.Update -= OnFrameworkUpdate;
        glamourer.LocalPlayerEquipmentChanged -= OnEquipmentChanged;
        glamourer.LocalPlayerStateChanged -= OnEquipmentChanged;
        penumbra.LocalPlayerRedrawn -= OnRedrawn;
        penumbra.PlayerCollectionChanged -= OnCollectionChanged;
        penumbra.ModAdded -= OnModsChanged;
        penumbra.ModDeleted -= OnModsChanged;
        penumbra.ModSettingChanged -= OnModSettingChanged;
        penumbra.PenumbraReady -= RequestIndexSoon;
        CancelAll();
        detections.Flush();   // a reading made in a batch the unload cut short is still a good reading
    }

    private bool Enabled
    {
        get
        {
            bool? harness = null;
            HarnessEnabled(ref harness);
            return EffectiveEnabled(config.PluginEnabled, config.AutoRefitEnabled, harness);
        }
    }

    /// <summary>Whether auto refit acts: the plugin is on, and the test harness's session override (when it set one) or
    /// else the user's setting says so. Also what <c>AutoWritersOn</c> reports.</summary>
    internal static bool EffectiveEnabled(bool pluginEnabled, bool setting, bool? harnessOverride)
        => pluginEnabled && (harnessOverride ?? setting);

    /// <summary>The effective switch, for the harness's <c>AutoWritersOn</c>.</summary>
    internal bool EffectivelyEnabled => Enabled;

    /// <summary>The QA test harness's session-only override (local builds only; compiled out of every CI build).</summary>
    partial void HarnessEnabled(ref bool? on);

    /// <summary>A refit was written into <paramref name="modDir"/> and switched on; the harness lists those made while
    /// its override stands. Worker or framework thread.</summary>
    partial void HarnessNoteRefit(string modDir);

    /// <summary>Whether refits bring the new body's pubes in: <see cref="Configuration.AutoRefitPubes"/>, or the QA test
    /// harness's session-only override of it (local builds only). Any thread.</summary>
    internal bool CarryPubesNow
    {
        get
        {
            bool pubes = config.AutoRefitPubes;
            HarnessPubes(ref pubes);
            return pubes;
        }
    }

    /// <summary>The QA test harness's session-only override of <see cref="Configuration.AutoRefitPubes"/>.</summary>
    partial void HarnessPubes(ref bool pubes);

    // ── signals ─────────────────────────────────────────────────────────────

    private void OnEquipmentChanged() => RequestWalkIn(EquipSettleMs);

    private void OnRedrawn() => RequestWalkIn(RedrawDebounceMs);

    /// <summary>Another collection is another look: what was seen in the old one says nothing, and what was queued for
    /// it would be switched on in the wrong place.</summary>
    private void OnCollectionChanged()
    {
        CancelAll();
        RequestWalkIn(RedrawDebounceMs);
    }

    private void OnModsChanged(string _) => RequestIndexIn(IndexDebounceMs);

    private void OnModSettingChanged(Penumbra.Api.Enums.ModSettingChange change, Guid collection, string modDir,
                                     bool inherited)
    {
        // Only an edit can change which sizes a mod publishes; a setting change cannot. Proteus's own managed mod is
        // rewritten by every composite and is never a body, so its edits are not a reason to look at 1000 mods again.
        if (change == Penumbra.Api.Enums.ModSettingChange.Edited
            && !string.Equals(modDir, SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase))
            RequestIndexIn(IndexDebounceMs);
    }

    private void RequestWalkIn(int ms)
    {
        if (disposed || !Enabled) return;
        Interlocked.Exchange(ref walkDueAt, Environment.TickCount64 + ms);
    }

    private void RequestIndexSoon() => RequestIndexIn(0);

    /// <summary>
    /// The mods changed. With auto refit off and the body list off screen, nobody needs the index now: drop it instead of
    /// listing every mod folder, and let whoever needs it next refresh it (a refit does so inline).
    /// </summary>
    private void RequestIndexIn(int ms)
    {
        if (indexSchedule.Changed(Environment.TickCount64, ms, Enabled) != BodyIndexSchedule.Change.MarkStale) return;
        Index.MarkStale();
        Io?.Count(IoCounters.BodyIndexDeferred);
        if (Interlocked.Exchange(ref deferralLogged, 1) == 0)
            log.Debug("[Proteus] auto refit: off — body mod index left until it is needed");
    }

    /// <summary>Re-read the body mods now, for the settings' body list. Safe from the framework thread.</summary>
    public void RefreshBodies() => indexSchedule.Asked(Environment.TickCount64);

    /// <summary>
    /// The settings' body list is on screen this frame: mod events refresh the index while it is, and reopening it after
    /// the index was dropped reads the bodies again. Framework thread.
    /// </summary>
    public void NoteBodiesShown()
        => indexSchedule.Shown(Environment.TickCount64, Index.Current != null, Volatile.Read(ref indexing) != 0);

    /// <summary>Refit every piece being worn now, as if each had just been put on.</summary>
    public void RunNow()
    {
        Interlocked.Exchange(ref forcedAt, Environment.TickCount64);
        ForgetOutcome();
        forceAll = true;
        Interlocked.Exchange(ref walkDueAt, Environment.TickCount64 + 1);
    }

    /// <summary>Drop what the last refit or undo said ("won't be refitted again"): a piece found right as it is says nothing
    /// new, and the old line would no longer be true.</summary>
    private void ForgetOutcome()
    {
        if (!current.Busy) current = new View();
    }

    /// <summary>How long undo waits for a refit already running to finish before taking things out from under it.</summary>
    private const int UndoWaitMs = 30_000;

    private int undoing;

    /// <summary>An undo of the automatic refit is under way (see <see cref="UndoWorn"/>).</summary>
    public bool Undoing => Volatile.Read(ref undoing) != 0;

    /// <summary>
    /// Take back the automatic refit of what the player is wearing now, for one who does not like it: per body slot, the
    /// size it saved that the slot draws is taken out of the mod (see <see cref="AutoRefitUndo"/>), a mod it made for
    /// the game's gear is deleted once that leaves it empty, the group is put back to what was ticked before (where that
    /// was recorded — see <see cref="AutoRefitPreference.Before"/>), and the piece is remembered as declined in this
    /// collection (<see cref="AutoRefitPreference.Declined"/>) so it is not refitted again the next time it is put on.
    /// The author's own size switched on in a refit's stead is switched back the same way. A size made by hand in the
    /// Body size tool is left alone, and so is every refit not being worn. Framework thread; the work runs in the
    /// background and its outcome shows in <see cref="Current"/>.
    /// </summary>
    public void UndoWorn() => UndoWorn(null);

    /// <inheritdoc cref="UndoWorn()"/>
    /// <param name="onlyModDir">Only the pieces worn from this mod (one row's undo, and the harness's one-mod undo, #122):
    /// only that mod's slots are cancelled too, so a piece of another mod keeps its queued turn. Null: every worn piece, as
    /// the button does.</param>
    /// <param name="onlySlot">Of those, only the piece in this slot; another worn piece keeps its size unless one option
    /// sizes both.</param>
    internal void UndoWorn(string? onlyModDir, string? onlySlot = null)
    {
        if (disposed || Interlocked.Exchange(ref undoing, 1) != 0) return;

        string? modsRoot = penumbra.GetModDirectory();
        var collection = penumbra.GetPlayerCollection();
        // Every worn piece, for what goes back with the undone ones; and the undone ones.
        var allWorn = ReadWorn(penumbra.GetActivePlayerModelPaths(), modsRoot, out _);
        var undone = AutoRefitUndo.SlotsToUndo(allWorn.Select(kv => (kv.Key, kv.Value.ModDir)), onlyModDir, onlySlot);
        var worn = allWorn.Where(kv => undone.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (modsRoot is not { Length: > 0 } || collection is not { } c || worn.Count == 0
            || !config.AutoRefitByCollection.TryGetValue(c.Id.ToString("D"), out var pref))
        {
            current = new View(Strings.AutoRefit.UndoNothing);
            Volatile.Write(ref undoing, 0);
            return;
        }

        // Nothing queued for these pieces may run after them: what is worn is about to be put back. Only these mods': a
        // piece put on in another slot and not refitted yet keeps its turn. Every slot of the mod, whichever is undone:
        // its other piece's job would read options that are changing.
        CancelSlots(AutoRefitUndo.SlotsToUndo(allWorn.Select(kv => (kv.Key, kv.Value.ModDir)), onlyModDir, null));
        Task? job;
        lock (queueGate) job = runner;
        current = new View(Strings.AutoRefit.UndoWorking, Busy: true);

        _ = Task.Run(async () =>
        {
            try
            {
                // A refit already saving finishes first: undone under its feet, its save would land after the undo.
                if (job != null) await Task.WhenAny(job, Task.Delay(UndoWaitMs));

                // What is ticked, before any option is taken out: Penumbra keeps a multi-choice group's ticks by position,
                // so afterwards they name other options.
                var was = await OnFramework(() =>
                {
                    var effective = penumbra.GetCollectionModSettings(c.Id, ignoreTemporary: false);
                    var underneath = effective != null && worn.Values.Any(w => SettingsOf(effective, w.ModDir) is { Temporary: true })
                        ? penumbra.GetCollectionModSettings(c.Id, ignoreTemporary: true)
                        : effective;
                    return (Pref: pref.Copy(), Effective: effective, Underneath: underneath);
                });
                static List<string>? TicksIn(IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? all, string dir, string group)
                    => OptionsOf(all, dir)?.FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value;

                // The groups that go back, per mod, and the worn pieces going with them, read before the undo edits the
                // manifest: the piece's refits', and the ones switched to a size the mod already had.
                var plans = new List<(string Dir, AutoRefitUndo.GroupPlan Plan)>();
                // A mod whose groups can't be read now is left alone: its size would go and nothing be put back for it.
                var unread = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var mod in worn.Values.Where(w => w.ModDir != null).GroupBy(w => w.ModDir!, StringComparer.OrdinalIgnoreCase))
                {
                    var unreadGroups = new List<string>();
                    var modPlans = AutoRefitUndo.PlansFor(Path.Combine(modsRoot, mod.Key), mod.Select(w => w.GamePath).ToList(),
                                                          was.Pref, g => TicksIn(was.Effective, mod.Key, g), unreadGroups);
                    if (unreadGroups.Count == 0) plans.AddRange(modPlans.Select(plan => (mod.Key, plan)));
                    else
                    {
                        unread.Add(mod.Key);
                        log.Warning("[Proteus] auto refit undo: {0} left as it is, [{1}] can't be read", mod.Key,
                                    string.Join(", ", unreadGroups));
                    }
                }

                // Per slot: the piece's automatic refits, on disk — by the piece, whichever size it draws right now. A
                // piece with only sizes made by hand has nothing of the automatic refit's to take out.
                var results = new List<(Worn Worn, AutoRefitUndo.ModResult Result)>();
                foreach (var (slot, piece) in worn)
                {
                    if (piece.ModDir is not { } dir)
                    {
                        log.Information("[Proteus] auto refit undo: {0} {1} is the game's own, nothing to undo", slot, piece.GamePath);
                        continue;
                    }
                    if (unread.Contains(dir)) continue;
                    if (AutoRefitUndo.Undo(Path.Combine(modsRoot, dir), piece.GamePath) is { } result)
                    {
                        results.Add((piece, result));
                        log.Information("[Proteus] auto refit undo: {0} {1}: removed [{2}] from {3}{4}{5}", slot, piece.GamePath,
                                        string.Join(", ", result.Removed), dir,
                                        result.Failed.Count > 0 ? "; failed [" + string.Join("; ", result.Failed) + "]" : "",
                                        result.Empty ? "; mod now empty, deleting" : "");
                    }
                    else if (!plans.Any(p => string.Equals(p.Dir, dir, StringComparison.OrdinalIgnoreCase)))
                        log.Information("[Proteus] auto refit undo: {0} {1} in {2} has no automatic refit (drawing {3})", slot,
                                        piece.GamePath, dir, piece.Rel ?? "");
                }

                await OnFramework(() =>
                {
                    foreach (var r in results.Select(r => r.Result).Reverse().DistinctBy(r => r.Dir, StringComparer.OrdinalIgnoreCase))
                    {
                        if (r.Empty)
                            log.Information("[Proteus] auto refit undo: deleting {0}: {1}", r.Dir, penumbra.DeleteModDirectory(r.Dir));
                        else if (results.Any(o => o.Result.Removed.Count > 0
                                                  && string.Equals(o.Result.Dir, r.Dir, StringComparison.OrdinalIgnoreCase)))
                        {
                            compositor.ExpectOwnModEdit(r.Dir, "auto refit");
                            penumbra.ReloadModDirectory(r.Dir);
                        }
                    }
                    return true;
                });

                // On a later frame than the reloads, as Apply does: a setting written into a mod Penumbra is still
                // re-reading is lost.
                await Task.Delay(250);
                int restored = await OnFramework(() =>
                {
                    int count = 0;
                    var keys = plans.Where(p => !results.Any(r => r.Result.Empty
                                                                  && string.Equals(r.Result.Dir, p.Dir, StringComparison.OrdinalIgnoreCase)))
                                    .ToList();
                    // Every mod's settings once for the whole loop, not once per group per call (see Apply).
                    var effective = penumbra.GetCollectionModSettings(c.Id, ignoreTemporary: false);
                    var back = new List<(string Dir, AutoRefitUndo.GroupPlan Plan, AutoRefitUndo.Restored To)>();
                    foreach (var (dir, plan) in keys)
                    {
                        var removed = results.Where(r => string.Equals(r.Result.Dir, dir, StringComparison.OrdinalIgnoreCase)
                                                         && r.Result.Groups.Contains(plan.Group, StringComparer.OrdinalIgnoreCase))
                                             .SelectMany(r => r.Result.Removed).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        // A mod still inheriting has no ticks of its own to write back.
                        var own = SettingsOf(was.Underneath, dir) is { Inherited: false } ? TicksIn(was.Underneath, dir, plan.Group) : null;
                        // By what the hold had before the edit, as the collection's own.
                        var held = designs.HeldSelection(c.Id, dir, plan.Group, was.Effective);
                        back.Add((dir, plan, AutoRefitUndo.PutBack(pref, plan, own, held, removed)));
                    }
                    foreach (var (dir, plan, to) in back)
                    {
                        // The collection's own setting, from what it had. A mod that had none — inherited, or never
                        // set — is handed back to inheritance instead, unless another group of it still carries a
                        // refit here: inheriting drops the whole mod's own setting, that refit with it.
                        bool stillSwitched = pref.SwitchedOn.Any(k => k.StartsWith(dir + "|", StringComparison.OrdinalIgnoreCase));
                        // Per mod: kept while another group of it is still switched, and used by the last one undone.
                        if (!stillSwitched && pref.InheritedBefore.Remove(dir))
                        {
                            var ec = penumbra.SetModInherited(c.Id, dir);
                            log.Information("[Proteus] auto refit undo: {0} back to inheriting its setting: {1}", dir, ec);
                            if (ec is Penumbra.Api.Enums.PenumbraApiEc.Success or Penumbra.Api.Enums.PenumbraApiEc.NothingChanged)
                                count++;
                        }
                        else if (to.Own != null)
                        {
                            var ec = penumbra.SetModOption(c.Id, dir, plan.Group, to.Own);
                            log.Information("[Proteus] auto refit undo: {0} / {1} back to [{2}]: {3}", dir, plan.Group,
                                            string.Join(", ", to.Own), ec);
                            if (ec is Penumbra.Api.Enums.PenumbraApiEc.Success or Penumbra.Api.Enums.PenumbraApiEc.NothingChanged)
                                count++;
                        }

                        // A design's hold, from what IT had — whatever the collection's own setting answered: an own
                        // setting already as it was says nothing about the hold, which may still name the refit just
                        // removed.
                        if (to.Held != null) ChangeHold(c.Id, dir, plan.Group, to.Held, effective);
                    }

                    // Remembered, so the piece is not refitted again the next time it goes on. The game's own gear is
                    // drawn from the game once its mod is gone, which is another key. Only the pieces undone — and those
                    // an undone option served with them (see AutoRefitUndo.ModResult.Paths): another piece of the same
                    // mod with a refit of its own keeps it.
                    foreach (var (piece, r) in results)
                    {
                        pref.Declined.Add(piece.Key);
                        if (r.Empty) pref.Declined.Add(new Worn(piece.GamePath, null, null).Key);
                        // The other pieces the options taken out served — the legs of an option sizing the chest and the
                        // legs together, gone with the chest — where worn or refitted: their own undo found nothing.
                        var wornHere = allWorn.Values.Where(w => string.Equals(w.ModDir, r.Dir, StringComparison.OrdinalIgnoreCase))
                                                     .Select(w => w.GamePath);
                        foreach (string path in AutoRefitUndo.ToDecline(r.Paths, r.Recorded, wornHere))
                            pref.Declined.Add(new Worn(path, r.Dir, null).Key);
                    }
                    // And a size the mod already had, switched back: the piece undone, and every other it sized.
                    foreach (var (dir, plan) in keys)
                    {
                        var wornHere = allWorn.Values.Where(w => string.Equals(w.ModDir, dir, StringComparison.OrdinalIgnoreCase)).ToList();
                        foreach (string path in AutoRefitUndo.GoingAlong(plan, TicksIn(was.Effective, dir, plan.Group), wornHere.Select(w => w.GamePath)))
                            pref.Declined.Add(new Worn(path, dir, null).Key);
                    }

                    config.Save();
                    // The redraw only shows what the undo changed: nothing undone, nothing to show.
                    if (AutoRefitDecisions.UndoRedraws(results.Count, keys.Count))
                        compositor.RedrawForChangedModel("auto refit undone");
                    return count;
                });

                int removed = results.Sum(r => r.Result.Removed.Count), failed = results.Sum(r => r.Result.Failed.Count) + unread.Count;
                int gone = results.Count(r => r.Result.Empty);
                current = failed > 0
                    ? new View(string.Format(Strings.AutoRefit.UndoPartialFmt, removed, failed), Failed: true)
                    : removed == 0 && restored == 0 && plans.Count == 0
                        ? new View(Strings.AutoRefit.UndoNothing)
                        : new View(UndoneMessage(removed, gone, restored));
            }
            catch (OperationCanceledException)
            {
                // Unloading: nothing to tell anyone.
            }
            catch (Exception e)
            {
                log.Error(e, "[Proteus] auto refit undo failed");
                current = new View(string.Format(Strings.AutoRefit.UndoFailedFmt, e.Message), Failed: true);
            }
            finally
            {
                Volatile.Write(ref undoing, 0);
            }
        });
    }

    /// <summary>What an undo that worked says: nothing removed, only a size the mod already had switched back, is its own
    /// line.</summary>
    internal static string UndoneMessage(int removed, int gone, int restored)
        => removed == 0 && gone == 0 && restored > 0
            ? Strings.AutoRefit.UndoBack
            : string.Format(Strings.AutoRefit.UndoDoneFmt, removed, gone);

    // ── the framework thread ────────────────────────────────────────────────

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (disposed) return;

        if (refitMods.Pump() is { } made) log.Information("[Proteus] auto refit: {0}", made);

        if (Volatile.Read(ref indexing) == 0 && indexSchedule.TakeDue(Environment.TickCount64))
            StartIndexRefresh();

        PumpFills();

        bool enabled = Enabled;
        if (enabled && !wasEnabled)
        {
            // Mods changed while it was off, or the bodies were never read: read them now.
            indexSchedule.Enabled(Environment.TickCount64, Index.Current != null);
            // Switching it on takes note of what is worn rather than refitting all of it.
            lastSeen = null;
            RequestWalkIn(RedrawDebounceMs);
        }
        else if (!enabled && wasEnabled)
        {
            CancelAll();
        }
        wasEnabled = enabled;
        if (!enabled) return;

        long due = Interlocked.Read(ref walkDueAt);
        if (due == 0 || Environment.TickCount64 < due) return;
        Interlocked.CompareExchange(ref walkDueAt, 0, due);

        try
        {
            var clock = Stopwatch.StartNew();
            Walk();
            if (clock.ElapsedMilliseconds > SlowFrameMs)
                log.Warning("[Proteus] auto refit: reading what is worn took {0} ms", clock.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Proteus] auto refit: reading what the character wears failed");
        }
    }

    // ── sizes waiting for what is worn (see AutoRefitPreference.PendingFill) ──

    private const int FillEveryMs = 2000;
    private long fillDueAt;
    private int filling;

    /// <summary>Per collection, the parts last given their body's first size for want of a worn one — for Settings to
    /// say so until a size is chosen there.</summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> prefilled = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The parts of a collection given their body's first size, for Settings; empty for none.</summary>
    internal IReadOnlyList<string> PrefilledIn(string collectionKey)
        => prefilled.TryGetValue(collectionKey, out var parts) ? parts : [];

    /// <summary>Note, or with nothing forget, the parts of a collection given their body's first size.</summary>
    internal void NotePrefilled(string collectionKey, IReadOnlyList<string> parts)
    {
        if (parts.Count == 0) prefilled.TryRemove(collectionKey, out _);
        else prefilled[collectionKey] = parts;
    }

    /// <summary>
    /// Fill the sizes waiting for what the character wears (see <see cref="AutoRefitDecisions.ApplySnapshot"/>), now and
    /// then, whether or not Settings is open. Framework thread: only Penumbra is asked here — a handful of game paths —
    /// the answers matched to sizes on a worker, as a refit does (touching every size's file is too long for a frame),
    /// and put into the settings back here. A collection not worn now has nothing worn to read, and fills from its
    /// fallback at once. One reading in flight at a time.
    /// </summary>
    private void PumpFills()
    {
        long now = Environment.TickCount64;
        if (now < fillDueAt || Volatile.Read(ref filling) != 0) return;
        fillDueAt = now + FillEveryMs;
        if (Index.Current is not { } state) return;
        var waiting = config.AutoRefitByCollection.Where(p => p.Value.PendingFill.Count > 0).ToList();
        if (waiting.Count == 0) return;
        if (LiveCharacter.PlayerSkeleton(Plugin.ObjectTable) is not { } skeleton) return;   // the race decides the sizes
        string race = $"{skeleton.GenderRace:D4}";
        var activeId = penumbra.GetPlayerCollection()?.Id;
        string? active = activeId?.ToString("D");

        bool saved = false;
        foreach (var (key, pref) in waiting)
        {
            if (string.Equals(key, active, StringComparison.OrdinalIgnoreCase)) continue;
            saved |= Fill(key, pref, new AutoRefitTargets(pref, state.Find, race), null);
        }
        if (saved) config.Save();

        if (active == null || !config.AutoRefitByCollection.TryGetValue(active, out var worn) || worn.PendingFill.Count == 0)
            return;
        var targets = new AutoRefitTargets(worn, state.Find, race);
        var slots = worn.PendingFill.Keys.ToList();
        var readIn = slots.ToDictionary(s => s, worn.BodyOf, StringComparer.Ordinal);
        var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var ticked = new Dictionary<string, IReadOnlyDictionary<string, List<string>>?>(StringComparer.Ordinal);
        foreach (string slot in slots)
            if (targets.Catalog(slot) is { } catalog)
            {
                foreach (string path in AutoRefitTargets.GamePathsOf(catalog, slot, race))
                    resolved[path] = penumbra.ResolvePlayer(path);
                // Which chest is worn, of a body whose chests are sizes (NIRÆ): its ticked Chest option.
                ticked[slot] = activeId is { } id ? penumbra.GetModSettings(id, worn.BodyOf(slot))?.Options : null;
            }

        Interlocked.Exchange(ref filling, 1);
        _ = Task.Run(() => slots.ToDictionary(s => s, s => targets.Catalog(s) is { } c
                                                   ? AutoRefitTargets.WornFrom(c, s, race, resolved, ticked.GetValueOrDefault(s))
                                                   : null, StringComparer.Ordinal))
                .ContinueWith(read =>
                {
                    try
                    {
                        if (disposed) return;
                        _ = Plugin.Framework.RunOnFrameworkThread(() =>
                        {
                            try
                            {
                                if (read.IsFaulted)
                                {
                                    log.Warning(read.Exception, "[Proteus] auto refit: reading the sizes worn failed");
                                    return;
                                }
                                if (disposed || !config.AutoRefitByCollection.TryGetValue(active, out var live)) return;
                                if (Fill(active, live, new AutoRefitTargets(live, state.Find, race, read.Result,
                                                                            s => ticked.GetValueOrDefault(s)), readIn))
                                    config.Save();
                            }
                            catch (Exception ex)
                            {
                                log.Warning(ex, "[Proteus] auto refit: filling the sizes chosen failed");
                            }
                            finally
                            {
                                Interlocked.Exchange(ref filling, 0);
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Exchange(ref filling, 0);
                        log.Warning(ex, "[Proteus] auto refit: could not reach the framework to fill the sizes chosen");
                    }
                }, TaskScheduler.Default);
    }

    /// <summary>One collection's waiting sizes filled; whether anything changed. Framework thread.</summary>
    private bool Fill(string key, AutoRefitPreference pref, AutoRefitTargets targets,
                      IReadOnlyDictionary<string, string>? readIn)
    {
        if (!AutoRefitDecisions.ApplySnapshot(pref, targets, readIn, out var first)) return false;
        // By the parts alone: a collection is often named after a character, and logs travel.
        log.Information("[Proteus] auto refit: sizes filled: {0}{1}",
                        string.Join(", ", AutoRefitDecisions.Slots.Select(s => $"{s} {pref.SizeOf(s)?.Name ?? "-"}")),
                        first.Count > 0 ? $" (first size for {string.Join(", ", first)})" : "");
        if (first.Count > 0) NotePrefilled(key, first.Concat(PrefilledIn(key)).Distinct().ToList());
        return true;
    }

    private void StartIndexRefresh()
    {
        var mods = penumbra.GetAllMods();
        string? modsRoot = penumbra.GetModDirectory();
        if (mods == null || modsRoot == null) return;
        if (Interlocked.CompareExchange(ref indexing, 1, 0) != 0) return;
        Io?.Count(IoCounters.BodyIndexRefreshes);
        Task.Run(() =>
        {
            try
            {
                var bodies = Index.Refresh(mods, modsRoot);
                log.Debug("[Proteus] auto refit: {0} body mod(s) installed", bodies.Count);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Proteus] auto refit: reading the body mods failed");
            }
            finally
            {
                Interlocked.Exchange(ref indexing, 0);
            }
        });
    }

    /// <summary>
    /// A mod renamed in Penumbra. What is queued or running for it is dropped — a refit in flight would write into the
    /// folder that is gone — and those slots are looked at again; the last look's other slots of it name the new folder,
    /// so a renamed piece already refitted is not taken for one newly put on. Framework thread, called by
    /// <see cref="ModMoveService"/>.
    /// </summary>
    public void OnModMoved(string oldDir, string newDir)
    {
        List<string> slots;
        lock (queueGate)
        {
            slots = queue.Where(kv => RequestTargets(kv.Value.Worn.ModDir, oldDir)).Select(kv => kv.Key).ToList();
            if (runningSlot != null && RequestTargets(runningModDir, oldDir)) slots.Add(runningSlot);
        }
        if (slots.Count > 0)
        {
            CancelSlots(slots);
            log.Information("[Proteus] auto refit: {0} was renamed to {1} — what was queued for it ({2}) is looked at again",
                            oldDir, newDir, string.Join(", ", slots));
            RequestWalkIn(EquipSettleMs);
        }
        lastSeen = ModMoveMigration.MoveWorn(lastSeen, oldDir, newDir);
        RequestIndexIn(IndexDebounceMs);
    }

    /// <summary>Whether a queued or running request for <paramref name="requestModDir"/> is for the renamed mod.</summary>
    internal static bool RequestTargets(string? requestModDir, string oldDir) => ModMoveMigration.Same(requestModDir, oldDir);

    /// <summary>Read what each body slot draws, and queue the pieces that are new since the last look.</summary>
    private void Walk()
    {
        // A rename not handled yet: what is worn names the new folder and the last look the old one, so every renamed
        // piece would look newly put on. Look once it is handled.
        if (penumbra.MovePending)
        {
            RequestWalkIn(BlankRetryMs);
            return;
        }

        var models = penumbra.GetActivePlayerModelPaths();
        if (!DrawnModelPaths.HasBodySlotModel(models))
        {
            // Most likely mid-rebuild: a drawn character always has a body slot.
            if (++blanks < 4) RequestWalkIn(BlankRetryMs);
            return;
        }
        blanks = 0;

        if (penumbra.GetPlayerCollection() is not { } collection) return;
        if (seenIn != collection.Id)
        {
            seenIn = collection.Id;
            lastSeen = null;
        }

        var read = ReadWorn(models, penumbra.GetModDirectory(), out var resolvedOf);

        bool all = forceAll;
        forceAll = false;
        // A piece drawn from the Studio's live preview is the mod's own file standing in, and comes down again: neither
        // the push nor the take-down is a change (#100), and a shoe, glove or accessory waits while its chest or legs piece
        // is previewed.
        var previewed = AutoRefitDecisions.PreviewedSlots(resolvedOf.Select(kv => (kv.Key, kv.Value.Resolved)), LiveBrushPreview.IsPreviewFile);
        bool MayRefit(string s) => AutoRefitDecisions.ShouldRefit(s, read[s], config.AutoRefitVanilla, resolvedOf[s].Outside)
                                       is AutoRefitDecisions.Skip.None
                                   || (all && AutoRefitDecisions.ShouldRefit(s, read[s], config.AutoRefitVanilla, resolvedOf[s].Outside)
                                              is AutoRefitDecisions.Skip.OwnRefit);
        var step = AutoRefitDecisions.PreviewStep(lastSeen, read, previewed, unseenBehindPreview, all, MayRefit);
        unseenBehindPreview = step.NoteOnly;
        lastSeen = step.Look;
        foreach (string slot in step.Previewed)
        {
            if (all)
                log.Information("[Proteus] auto refit: {0} {1} is shown from the Studio's live preview; left until the preview comes down",
                                slot, read[slot].GamePath);
            else
                log.Debug("[Proteus] auto refit: {0} {1} is shown from the Studio's live preview; left until the preview comes down",
                          slot, read[slot].GamePath);
        }
        foreach (string slot in step.Deferred)
            log.Information("[Proteus] auto refit: {0} {1} waits for the chest/legs piece shown from the Studio's live preview{2}",
                            slot, read[slot].GamePath,
                            all ? " (press Refit what I'm wearing now again once the preview is down)" : "");
        var now = read;
        var changed = step.Changed;
        if (changed.Count == 0) return;

        if (!config.AutoRefitByCollection.TryGetValue(collection.Id.ToString("D"), out var pref) || !pref.HasAnyBody())
        {
            log.Debug("[Proteus] auto refit: {0} has no preferred body, nothing refitted", collection.Name);
            return;
        }

        long tick = Environment.TickCount64;
        foreach (string slot in changed)
            WalkSlot(slot, now, resolvedOf, pref, collection.Id, all, tick);
    }

    /// <summary>A collection's auto refit preference, or null: read here so the harness partial never names the
    /// configuration (it may not write it — ADR 0002).</summary>
    private AutoRefitPreference? PreferenceOf(Guid collectionId)
        => config.AutoRefitByCollection.TryGetValue(collectionId.ToString("D"), out var pref) ? pref : null;

    /// <summary>
    /// One worn piece through the walk's checks — the just-refitted window, <see cref="AutoRefitDecisions.ShouldRefit"/>,
    /// a refit the player undid — and enqueued when it passes. Shared by <see cref="Walk"/> and the harness's <c>RunNowFor</c>,
    /// so a forced refit of one mod is exactly the walk's. Framework thread.
    /// </summary>
    /// <returns>"enqueued", or why not: "just-refitted", "declined", "skipped:&lt;reason&gt;".</returns>
    private string WalkSlot(string slot, Dictionary<string, Worn> now,
                            Dictionary<string, (string? Resolved, string? Root, bool Outside)> resolvedOf,
                            AutoRefitPreference pref, Guid collectionId, bool all, long tick)
    {
        // Before anything that speaks or forgets an undo.
        if (AutoRefitDecisions.LeftByNone(pref, slot))
        {
            log.Debug("[Proteus] auto refit: {0} {1} left alone: its part is set to None", slot, now[slot].GamePath);
            return "skipped:PartNone";
        }
        var worn = now[slot];
        var (resolved, root, outside) = resolvedOf[slot];
        if (ours.TryGetValue(slot + "|" + worn.GamePath, out long until) && tick < until) return "just-refitted";
        // Picked in the Studio: the player's choice, whatever size the collection is set to.
        long asked = all ? Interlocked.Read(ref forcedAt) : tick;
        if (GivesWayToPick(worn.ModDir, all, asked))
        {
            log.Information("[Proteus] auto refit: {0} {1} was picked in the Studio, left as picked", slot, worn.GamePath);
            return "skipped:StudioPick";
        }
        // Drawn from the Studio's live preview: the mod's own file standing in, never refitted (#100).
        if (AutoRefitDecisions.DrawnFromPreview(resolved, LiveBrushPreview.IsPreviewFile))
        {
            log.Debug("[Proteus] auto refit: {0} {1} is shown from the Studio's live preview; left until the preview comes down",
                      slot, worn.GamePath);
            return "skipped:" + AutoRefitDecisions.Skip.Previewed;
        }

        var skip = AutoRefitDecisions.ShouldRefit(slot, worn, config.AutoRefitVanilla, outside);
        // Forced, a worn own refit is traced back to the author's file it was cut from and that file refitted (#122): an
        // out-of-date refit is remade, a current one switched back on. Unforced, it is never refitted again.
        AutoRefitDecisions.Remake? remake = null;
        Worn? walked = null;
        Untraced? untraced = null;
        if (skip == AutoRefitDecisions.Skip.OwnRefit && all && worn.ModDir != null && root != null && worn.Rel != null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (src, why, feature) = OwnRefitSource.Resolve(root, worn.GamePath, worn.Rel, pref.Before, pref.HeldBefore,
                                                             penumbra.GetModSettings(collectionId, worn.ModDir)?.Options);
            long traceMs = clock.ElapsedMilliseconds;
            if (src == null)
            {
                if (why == OwnRefitSource.Why.Edited)
                    log.Information("[Proteus] auto refit: {0} {1}: {2} changed its refit after it was made; undo {2} first, "
                                  + "then refit what is worn", slot, worn.GamePath, feature ?? "");
                log.Information("[Proteus] auto refit: {0} {1} draws its refit ({2}); left as it is ({3}); traced in {4} ms",
                                slot, worn.GamePath, worn.Rel, OwnRefitSource.Code(why) + (feature == null ? "" : ": " + feature), traceMs);
                // A size of the chest, legs, shoes or gloves in the record: the author's own size, or another in its group,
                // may still be the one chosen. An accessory's record does not say which part its size is for.
                string? group = AutoRefitDecisions.IsAccessory(slot) ? null : GroupOfWorn(root, worn);
                if (group == null)
                {
                    SayUntraced(why, string.Format(Strings.AutoRefit.ItemInModFmt, worn.ModDir, SlotName(slot)));
                    return "skipped:OwnRefit:" + OwnRefitSource.Code(why);
                }
                untraced = new Untraced(group, why);
                skip = AutoRefitDecisions.Skip.None;
            }
            else
            {
                log.Information("[Proteus] auto refit: {0} {1} draws its refit {2} ({3}); remaking it from the author's {4} ({5}); "
                              + "traced in {6} ms", slot, worn.GamePath, src.OwnOption, worn.Rel, src.AuthorOption ?? "default data",
                                src.Rel, traceMs);
                remake = AutoRefitDecisions.Remake.From(src, worn.Rel);
                walked = worn;
                worn = worn with { Rel = src.Rel };
                resolved = src.Full;
                skip = AutoRefitDecisions.ShouldRefit(slot, worn, config.AutoRefitVanilla, outside);
            }
        }
        if (skip != AutoRefitDecisions.Skip.None)
        {
            // A garment the second skin is appended into is drawn from Proteus's managed mod, rebuilt from its own
            // file by every shell build: a refit saved into its mod would never reach what is drawn. Named, so a
            // report of one left unrefitted can be told apart from jewellery.
            if (skip == AutoRefitDecisions.Skip.Managed && AutoRefitDecisions.IsAccessory(slot)
                && compositor.GetAppendHostSource(worn.GamePath) is { } host)
                log.Information("[Proteus] auto refit: {0} {1} hosts the second skin (from {2}), left as it is", slot,
                                worn.GamePath, host);
            else
                log.Debug("[Proteus] auto refit: {0} {1} left alone ({2})", slot, worn.GamePath, skip);
            return "skipped:" + skip;
        }
        // Sized off, or kept outside, a chest or legs piece drawn from the live preview: waits until it comes down. The
        // only guard for the harness's raw read (RunNowFor), the walk's own step having deferred it already.
        if (AutoRefitDecisions.WaitsForPartner(slot, AutoRefitDecisions.PreviewedSlots(
                resolvedOf.Select(kv => (kv.Key, kv.Value.Resolved)), LiveBrushPreview.IsPreviewFile)))
        {
            log.Information("[Proteus] auto refit: {0} {1} waits for the chest/legs piece shown from the Studio's live preview",
                            slot, worn.GamePath);
            return "skipped:" + AutoRefitDecisions.Skip.PartnerPreviewed;
        }

        // A piece whose refit the player undid stays as it is — unless they ask for what they are wearing now.
        if (pref.Declined.Contains(worn.Key))
        {
            if (!all)
            {
                log.Information("[Proteus] auto refit: {0} {1} had its refit undone, left as it is", slot, worn.GamePath);
                return "declined";
            }
            pref.Declined.Remove(worn.Key);
            config.Save();
        }
        // An accessory is sized off the chest or legs piece worn with it, and a shoe or glove is kept outside it
        // (OutfitPartners): what those draw now, before their own refits switch them to another file.
        bool accessory = AutoRefitDecisions.IsAccessory(slot);
        var beside = accessory || slot is "_glv" or "_sho"
            ? AutoRefitDecisions.Slots.Where(s => s is "_top" or "_dwn" && now.ContainsKey(s))
                                      .ToDictionary(s => s, s => new Beside(now[s], resolvedOf[s].Resolved,
                                                                            resolvedOf[s].Root))
            : null;
        // Read only for a body piece drawn from a mod: one call per piece, on the framework thread.
        var modSettings = !accessory && worn.ModDir != null
                          && penumbra.GetModSettings(collectionId, worn.ModDir) is { } ms
            ? new PenumbraBridge.ModSettingsSnapshot(ms.Enabled, ms.Priority, ms.Options, Inherited: false, Temporary: false)
            : (PenumbraBridge.ModSettingsSnapshot?)null;
        Enqueue(new Request(slot, worn, resolved, root, collectionId, all, beside,
                            accessory ? AutoRefitTargets.ChosenOf(pref) : null, Walked: walked,
                            ModSettings: modSettings, Remake: remake, Untraced: untraced, AskedAt: asked,
                            LegsNone: pref.IsNone("_dwn"),
                            BodyPaths: now.Where(w => AutoRefitDecisions.Slots.Contains(w.Key))
                                          .ToDictionary(w => w.Key, w => w.Value.GamePath, StringComparer.Ordinal)));
        return "enqueued";
    }

    /// <summary>The group a worn size of ours is recorded in; null when the record does not name it.</summary>
    private static string? GroupOfWorn(string root, Worn worn)
    {
        var record = BodyRetargetWriter.ReadRecord(root);
        return record?.Options.FirstOrDefault(e => RefitCore.Normal(e.File) == RefitCore.Normal(worn.Rel!)
                                                   && string.Equals(e.GamePath, worn.GamePath, StringComparison.OrdinalIgnoreCase))
               is { } entry ? record.GroupOf(entry) : null;
    }

    /// <summary>What each body and accessory slot draws: the mod and file supplying it, or the game's own. Framework
    /// thread.</summary>
    /// <param name="resolvedOf">Per slot, the file the game resolved, the mod folder holding it, and whether it is a file
    /// outside Penumbra's mods altogether.</param>
    private Dictionary<string, Worn> ReadWorn(HashSet<string>? models, string? modsRoot,
                                              out Dictionary<string, (string? Resolved, string? Root, bool Outside)> resolvedOf)
    {
        var now = new Dictionary<string, Worn>(StringComparer.Ordinal);
        resolvedOf = new Dictionary<string, (string? Resolved, string? Root, bool Outside)>(StringComparer.Ordinal);
        foreach (var (suffix, gamePath) in DrawnModelPaths.EquippedPartModelsFromModels(models)
                                                          .Concat(DrawnModelPaths.EquippedAccessoryGarmentModelsFromModels(models)))
        {
            string slot = "_" + suffix;
            var (worn, resolved, root, outside) = Resolve(gamePath, modsRoot);
            now[slot] = worn;
            resolvedOf[slot] = (resolved, root, outside);
        }
        return now;
    }

    /// <summary>What one game path draws for the player: the mod and file supplying it, or the game's own. Framework
    /// thread.</summary>
    private (Worn Worn, string? Resolved, string? Root, bool Outside) Resolve(string gamePath, string? modsRoot)
    {
        string? resolved = penumbra.ResolvePlayer(gamePath);
        if (resolved == null || !Path.IsPathRooted(resolved)) return (new Worn(gamePath, null, null), null, null, false);
        if (modsRoot != null && HatCompatService.InMods(resolved, modsRoot, out string root, out string rel))
            return (new Worn(gamePath, Path.GetFileName(root), rel), resolved, root, false);
        return (new Worn(gamePath, null, null), resolved, null, true);
    }

    // ── the queue ───────────────────────────────────────────────────────────

    private void Enqueue(Request request)
    {
        lock (queueGate)
        {
            queue[request.Slot] = request;
            // A newer piece in the slot being refitted: the refit in flight is for something no longer worn.
            if (runningSlot == request.Slot) running?.Cancel();
            if (runner == null)
            {
                int id = ++runnerId;
                runner = Task.Run(() => RunQueue(id));
            }
            // Held from the first request, before its runner starts: nothing the batch causes may redraw in between.
            // Lock order: queueGate, then the hold's.
            compositor.HoldRedraws(AutoRefitDecisions.RunnerKey(runnerId), HoldLeaseMs, HoldCapMs);
        }
    }

    /// <summary>
    /// Which runner <see cref="runner"/> is. A runner only ever clears the field while it still holds its own id:
    /// clearing it after another had already been started in its place let a third start beside that one, and two
    /// refits then ran at once.
    /// </summary>
    private int runnerId;

    private void CancelAll()
    {
        lock (queueGate)
        {
            queue.Clear();
            running?.Cancel();
            // What the batch switched so far is drawn now, not when its runner gets round to draining.
            if (runner != null) compositor.ReleaseRedraws(AutoRefitDecisions.RunnerKey(runnerId), 0);
        }
        outcomes.Clear();
    }

    /// <summary>
    /// Drop what is queued or running for <paramref name="slots"/>, and forget having seen only the slots that actually
    /// had something dropped, so a piece put on and not refitted yet is looked at again on the next walk. Forgetting
    /// every slot made every worn piece look newly put on, and an undo refitted the jacket worn beside the boots it undid.
    /// </summary>
    private void CancelSlots(IReadOnlyCollection<string> slots)
    {
        var dropped = new List<string>();
        lock (queueGate)
        {
            foreach (string slot in slots)
                if (queue.Remove(slot)) dropped.Add(slot);
            if (runningSlot != null && slots.Contains(runningSlot))
            {
                running?.Cancel();
                dropped.Add(runningSlot);
            }
        }
        if (lastSeen != null)
            foreach (string slot in dropped) lastSeen.Remove(slot);
    }

    /// <summary>
    /// Put a selection into the design hold on a mod as well, where a design restore holds it — see
    /// <see cref="DesignBindingService.ChangeHeldOption"/>. A hold outranks the collection's own setting: without this a
    /// refit switched on "Success" and went on drawing the author's size. Framework thread.
    /// </summary>
    private void ChangeHold(Guid collection, string dir, string group, IReadOnlyList<string> selection,
                            Dictionary<string, PenumbraBridge.ModSettingsSnapshot>? effective)
    {
        if (designs.ChangeHeldOption(collection, dir, group, selection, effective) is { } ec)
            log.Information("[Proteus] auto refit: {0} is held by a design; {1} set to [{2}] there too: {3}", dir, group,
                            string.Join(", ", selection), ec);
    }

    private async Task RunQueue(int id)
    {
        string holdKey = AutoRefitDecisions.RunnerKey(id);
        bool releasedAtDrain = false;
        bool drained = false;   // waited for this round's own evaluations already
        try
        {
            while (!disposed)
            {
                Request? request = null;
                CancellationTokenSource? cts = null;
                bool letGo = false;
                lock (queueGate)
                {
                    string? next = AutoRefitDecisions.WornSlots.FirstOrDefault(queue.ContainsKey);
                    if (next == null && drained)
                    {
                        // Cleared under the same lock Enqueue starts a runner under: a request arriving after this
                        // starts a new runner, and one arriving before it was taken by the loop.
                        runner = null;
                        outcomes.Clear();
                        FlushSummary();
                        // The batch is done: its redraws and composites go as one, after the grace.
                        compositor.ReleaseRedraws(holdKey, ReleaseGraceMs);
                        releasedAtDrain = true;
                        batchSwitchedDirs.Clear();
                        batchOurs.Clear();
                    }
                    else if (next == null)
                        letGo = true;
                    else
                    {
                        request = queue[next];
                        queue.Remove(next);
                        cts = running = new CancellationTokenSource();
                        runningSlot = next;
                        runningModDir = request.Worn.ModDir;
                        drained = false;
                        compositor.HoldRedraws(holdKey, HoldLeaseMs, HoldCapMs);
                    }
                }
                if (letGo)
                {
                    // Out of the lock: wait for the evaluations this batch's own switches started, so the composite they
                    // set off is let go with the rest rather than after it, then look at the queue once more.
                    await DrainOwnEvaluations();
                    drained = true;
                    continue;
                }
                if (request == null || cts == null)
                {
                    // Outside the lock: writing the cache is a megabyte or two to disk, and Enqueue — called from the
                    // framework thread when gear changes — takes that lock, so the frame would wait for the disk.
                    detections.Flush();
                    return;
                }

                current = current with { Busy = true };
                // A refit reads hundreds of megabytes of models. A blocking full collection in the middle of that stops
                // every thread in the process, the game's included, for as long as it takes; this asks the collector
                // to do that work in the background instead while a refit runs.
                var latency = System.Runtime.GCSettings.LatencyMode;
                System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
                long allocated = GC.GetTotalAllocatedBytes();
                int blocking = GC.CollectionCount(2);
                var clock = Stopwatch.StartNew();
                try
                {
                    await RunJob(request, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    log.Information("[Proteus] auto refit: {0} {1} cancelled", request.Slot, request.Worn.GamePath);
                }
                catch (Exception ex)
                {
                    log.Error(ex, "[Proteus] auto refit: {0} failed", request.Worn.GamePath);
                    Fail(request, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt",
                                                    "[Proteus] Couldn't refit {0}: {1}"),
                                                Path.GetFileName(request.Worn.GamePath), ex.Message));
                }
                finally
                {
                    System.Runtime.GCSettings.LatencyMode = latency;
                    log.Information("[Proteus] auto refit: {0} took {1:F1} s, {2} MB allocated, {3} full collection(s)",
                                    request.Slot, clock.Elapsed.TotalSeconds,
                                    (GC.GetTotalAllocatedBytes() - allocated) / 1048576, GC.CollectionCount(2) - blocking);
                    lock (queueGate)
                    {
                        running = null;
                        runningSlot = null;
                    }
                    cts.Dispose();
                    current = current with { Busy = false };
                }
            }
        }
        finally
        {
            // Only while the field is still this runner: once the queue emptied, it may already hold the next one.
            lock (queueGate)
                if (runnerId == id)
                    runner = null;
            // Its own key only, and at once unless the drain already let it go.
            if (AutoRefitDecisions.RunnerExitRelease(releasedAtDrain) is { } grace)
                compositor.ReleaseRedraws(holdKey, grace);
            BodySizeMatch.ForgetCandidatesBeyond(CachedBodiesKept);
        }
    }

    /// <summary>
    /// At the end of a batch: wait (at most <see cref="DrainWaitMs"/>) for the body-mod evaluations and re-checks its
    /// own option switches set off, and run the walk's quiet on from the release the refits' redraw now waits for.
    /// </summary>
    private async Task DrainOwnEvaluations()
    {
        string[] dirs;
        lock (queueGate) dirs = [.. batchSwitchedDirs];
        var clock = Stopwatch.StartNew();
        while (!RedrawHold.ReleaseAfterWait(compositor.BodyEvaluationPending(dirs), clock.ElapsedMilliseconds, DrainWaitMs))
            await Task.Delay(50);

        long releaseAt = Environment.TickCount64 + ReleaseGraceMs;
        string[] pieces;
        lock (queueGate) pieces = [.. batchOurs];
        foreach (string piece in pieces)
            if (ours.TryGetValue(piece, out long until))
                ours[piece] = AutoRefitDecisions.QuietUntil(until, releaseAt, OwnChangeQuietMs);
    }

    // ── one refit ───────────────────────────────────────────────────────────

    /// <summary>What the framework thread hands a refit before it starts.</summary>
    /// <param name="Permanent">The collection's own settings, beneath any design's temporary ones: which body mods it has
    /// switched on, for the detection's cache key and its ties alike. The same object as <paramref name="Settings"/>
    /// when nothing is held temporarily.</param>
    /// <param name="Now">The piece's file read again as its job starts — see <see cref="AutoRefitDecisions.Reresolved"/>.
    /// Null for an accessory.</param>
    /// <param name="Drawn">Every model the character draws now, by game path: whether the other piece of a pair is
    /// worn.</param>
    /// <param name="GameBodyRaces">The races, of the piece's own and the shared shapes it falls through to, that the game
    /// ships bodies of (<c>"0201"</c>): which one the game's own racial gear is refitted as (see
    /// <see cref="RefitCore.Route"/>). Empty for a piece of the shared shapes, which is never bent down.</param>
    private sealed record Gathered(
        AutoRefitPreference Preference, IReadOnlyDictionary<string, string> Mods, string ModsRoot,
        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? Settings,
        RacialModelBake.Wearer? Wearer, byte[]? VanillaBytes, VanillaPick? Vanilla,
        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? Permanent,
        (Worn Worn, string? Resolved, string? Root)? Now = null, IReadOnlySet<string>? Drawn = null,
        IReadOnlySet<string>? GameBodyRaces = null);

    /// <summary>
    /// Run a short piece of a refit on the framework thread. Timed, because anything slow here is a frame the player
    /// sees drop: a hop over a few milliseconds is logged with what called it.
    /// <para/>
    /// After <see cref="Dispose"/> it throws <see cref="OperationCanceledException"/> instead. A refit's CPU work does not
    /// stop for the cancel — the planner and the writer never look at the token — so a refit caught by an unload or a
    /// dev reload would otherwise reload, select and redraw through bridges and a compositor already disposed; and the
    /// switch-on after a save runs with no token at all.
    /// <para/>
    /// The caller carries on on a WORKER afterwards, never on the framework thread — see <see cref="OffThread{T}"/>.
    /// Without it, everything a refit did after its first hop — sampling every body, ranking a pack's sizes, the refit
    /// itself, the save — ran inside the game's frame, and the game hung for as long as the refit took.
    /// </summary>
    private async Task<T> OnFramework<T>(Func<T> work, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (disposed) throw new OperationCanceledException("auto refit disposed");
        var hop = Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (disposed) throw new OperationCanceledException("auto refit disposed");
            var clock = Stopwatch.StartNew();
            try { return work(); }
            finally
            {
                if (clock.ElapsedMilliseconds > SlowFrameMs)
                    log.Warning("[Proteus] auto refit: framework-thread step at line {0} took {1} ms", line,
                                clock.ElapsedMilliseconds);
            }
        });
        return await OffThread(hop);
    }

    /// <summary>
    /// <paramref name="task"/>'s result, with whatever awaits it continuing on a thread-pool worker — never on the thread
    /// that completed it.
    /// <para/>
    /// An await continues INLINE on whichever thread completes what it awaited. <c>ConfigureAwait(false)</c> does not
    /// change that, and neither does <c>ConfigureAwaitOptions.ForceYielding</c>, which only yields when the task is
    /// already complete at the await — a hop to the framework thread completes a frame later, so with it the refit
    /// still ran inside the game's frame (testing-569/570 logged "running on the framework thread" on every refit, one
    /// of them 17 s). A completion source that runs its continuations asynchronously queues them instead.
    /// </summary>
    internal static async Task<T> OffThread<T>(Task<T> task)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = task.ContinueWith(t =>
        {
            if (t.IsFaulted) done.TrySetException(t.Exception!.InnerExceptions);
            else if (t.IsCanceled) done.TrySetCanceled();
            else done.TrySetResult(t.Result);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await done.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Log, once per refit, when work meant for a worker finds itself on the framework thread — the bug
    /// <see cref="OnFramework{T}"/> describes, should anything bring it back.
    /// </summary>
    private void AssertOffFramework(string step)
    {
        if (Plugin.Framework.IsInFrameworkUpdateThread)
            log.Error("[Proteus] auto refit: {0} is running on the framework thread — the game waits for it", step);
    }

    /// <summary>A framework-thread step longer than this is logged.</summary>
    private const long SlowFrameMs = 8;

    private async Task RunJob(Request r, CancellationToken ct)
    {
        // A garment on an accessory slot: see AutoRefitWatcher.Accessories.cs.
        if (AutoRefitDecisions.IsAccessory(r.Slot))
        {
            await RunAccessory(r, ct);
            return;
        }
        var clock = Stopwatch.StartNew();
        bool isVanilla = r.ModRoot == null;

        var g = await OnFramework(() => Gather(r));
        if (g == null) return;
        ct.ThrowIfCancellationRequested();

        // ── what it draws now, which an earlier job of this pass may have switched ──
        if (g.Now is { } now)
        {
            // A remake goes on while its own refit is still the one drawn; otherwise it is a plain forced refit (#122).
            var reread = AutoRefitDecisions.Reresolved(r.Worn, now.Worn, r.Remake?.OwnRel);
            r = r with { Remake = AutoRefitDecisions.RemakeAfterReread(r.Remake, reread, now.Worn) };
            switch (reread)
            {
                case AutoRefitDecisions.Reread.OwnRefit:
                    log.Information("[Proteus] auto refit: {0} {1} is already drawing a refit ({2}), nothing to do", r.Slot,
                                    r.Worn.GamePath, now.Worn.Rel ?? "");
                    return;
                case AutoRefitDecisions.Reread.Abandon:
                    // Drawn from the Studio's live preview: the walk keeps the piece as last seen while it is up, so it
                    // is forgotten here, to be looked at again once the preview comes down (#100).
                    bool previewed = AutoRefitDecisions.DrawnFromPreview(now.Resolved, LiveBrushPreview.IsPreviewFile);
                    // A walk is asked for too: the preview may have come down already, its walk having carried the piece.
                    if (previewed)
                        await OnFramework(() =>
                        {
                            bool forgot = lastSeen?.Remove(r.Slot) ?? false;
                            RequestWalkIn(RedrawDebounceMs);
                            return forgot;
                        });
                    log.Information("[Proteus] auto refit: {0} {1} is no longer drawn from {2}, left to the next look — {3}{4}",
                                    r.Slot, r.Worn.GamePath, r.Worn.ModDir ?? "the game",
                                    AutoRefitDecisions.AbandonDetail(now.Worn, r.Worn.ModDir,
                                        SettingsOf(g.Settings, r.Worn.ModDir), SettingsOf(g.Settings, now.Worn.ModDir),
                                        r.ModSettings),
                                    previewed ? " (shown from the Studio's live preview; looked at again once it comes down)" : "");
                    return;
                case AutoRefitDecisions.Reread.Retarget:
                    log.Information("[Proteus] auto refit: {0} {1}: its file changed since it was put on ({2} → {3}); "
                                  + "refitting what is drawn now", r.Slot, r.Worn.GamePath, r.Worn.Rel ?? "",
                                    now.Worn.Rel ?? "");
                    // The author's file now, whatever the size it was queued with could not be traced to.
                    r = r with { Worn = now.Worn, Resolved = now.Resolved, ModRoot = now.Root, Walked = r.Walked ?? r.Worn, Untraced = null };
                    break;
            }
        }

        // Kept current by Penumbra's add, delete and edit events; read fresh only before the first scan has finished.
        // The list and its version taken TOGETHER, and used for the whole refit: a refresh landing part way through must
        // not have the garment searched against one set of bodies and its reading filed under another's version.
        var state = Index.Current ?? Index.RefreshState(g.Mods, g.ModsRoot);
        string item = ItemName(r, g);
        string primary = r.Slot;
        // Each part onto its own body (see AutoRefitTargets); the garment named, routed and read by its own part's — for
        // shoes and gloves, the legs' or arms' they are refitted on.
        var targets = new AutoRefitTargets(g.Preference, state.Find, null);
        string leadSlot = AutoRefitTargets.LeadSlot(primary);
        if (targets.DirOf(leadSlot).Length == 0)
        {
            log.Debug("[Proteus] auto refit: no body is chosen for the {0} in this collection, {1} left as it is",
                      SlotName(leadSlot), item);
            return;
        }
        if (targets.Body(leadSlot) is not { } lead)
        {
            SayBodyMissing(r, targets.DirOf(leadSlot), leadSlot, item, targets);
            return;
        }

        // ── a size chosen for this part, before anything is read ──
        // Never a guess at the size itself: picking a body in Settings clears both sizes, and a refit in the moment before
        // they were chosen again took the body's first size — every piece put on came out in Neolithe "SFW XS". Hands and
        // feet follow whichever of chest and legs was chosen.
        // A shoe's or glove's legs or arms follow the other of chest and legs only on that one's body.
        string otherOfLead = leadSlot == "_top" ? "_dwn" : "_top";
        bool chosen = primary switch
        {
            "_top" => g.Preference.Chest != null,
            "_dwn" => g.Preference.Legs != null,
            _ => g.Preference.SizeOf(leadSlot) != null
                 || (g.Preference.SizeOf(otherOfLead) != null
                     && string.Equals(targets.DirOf(otherOfLead), lead.Dir, StringComparison.OrdinalIgnoreCase)),
        };
        if (!chosen)
        {
            Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.NoSizeChosen.Fmt",
                    "[Proteus] No {0} size is chosen for {1}, so {2} was left as it is. Choose one under /proteus > "
                  + "Settings."), SlotName(leadSlot), lead.Name, item), problem: true);
            return;
        }

        // ── the garment, baked for the wearer's race when it is drawn from another's ──
        byte[] bytes = isVanilla ? g.VanillaBytes ?? [] : await File.ReadAllBytesAsync(r.Resolved!, ct);
        if (bytes.Length == 0) return;

        List<PenumbraModMeta.Redirect> redirects = isVanilla ? [] : PenumbraModMeta.ReadAllRedirects(r.ModRoot!);
        var ownRecord = isVanilla ? null : BodyRetargetWriter.ReadRecord(r.ModRoot!);
        var targetRaces = RefitCore.RacesOf(lead.Catalog);
        bool TargetHas(ushort code) => targetRaces.Contains($"{code:D4}");
        // The game's own gear is read on the game's own bodies, which most races have none of; a mod's garment was
        // made on some body mod, read whichever it is.
        bool gameMade = GameGear(r, redirects, ownRecord);
        var route = g.Wearer == null
            ? RacialModelBake.Route.None
            : RefitCore.Route(r.Worn.GamePath, g.Wearer.Race, TargetHas,
                              AutoRefitDecisions.ShapeBodies(TargetHas, gameMade, g.GameBodyRaces), redirects, ownRecord);
        if (route.Any)
        {
            var made = route.Into(bytes, g.Wearer!, out string why);
            if (made != null)
            {
                log.Information("[Proteus] auto refit: {0} {1} from c{2:D4} to c{3:D4}", route.Down ? "shaped" : "baked",
                                r.Worn.GamePath, route.Drawn, route.To);
                bytes = made;
            }
            else
            {
                log.Warning("[Proteus] auto refit: could not {0} {1} to c{2:D4}: {3}", route.Down ? "shape" : "bake",
                            r.Worn.GamePath, route.To, why);
                route = RacialModelBake.Route.None;
            }
        }
        string savePath = route.SavePath(r.Worn.GamePath);
        string race = route.Any ? route.Race(r.Worn.GamePath)! : ReadAs(r.Worn.GamePath).Race;
        bool male = BodySizeCatalog.IsMaleRace(race);

        if (ModelPartReader.Read(bytes) is not { } garment)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item,
                               Strings.Parts.Unreadable));
            return;
        }
        var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);

        // The game's own body at this race, and where Penumbra resolves each part of the preferred body for the player:
        // both read through the game or Penumbra, so on the framework thread. Only the asking happens there — a body
        // part is a handful of game paths, but matching the answers to sizes touches every size's file on disk (Neolithe
        // has 114 chests), which is too long a stall for a frame.
        var bodyPaths = AutoRefitDecisions.Slots.SelectMany(s => targets.Catalog(s)?.For(s, race) ?? [])
                                                .Select(o => o.GamePath)
                                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                                .ToList();
        var (vanillaCat, resolved) = await OnFramework(() =>
        {
            var vanilla = VanillaBodyCatalog.Read(race, readGameFile);
            var answers = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in bodyPaths) answers[path] = penumbra.ResolvePlayer(path);
            return (vanilla, answers);
        });
        ct.ThrowIfCancellationRequested();
        var worn = new Dictionary<string, BodyOption?>(StringComparer.Ordinal);
        foreach (string slot in AutoRefitDecisions.Slots)
            worn[slot] = targets.Catalog(slot) is { } catalog
                ? RefitCore.WornOption(catalog, slot, race, path => resolved.GetValueOrDefault(path),
                                       OptionsOf(g.Settings, targets.DirOf(slot)))
                : null;
        var bodyTargets = targets;
        targets = targets.With(race, worn, s => OptionsOf(g.Settings, bodyTargets.DirOf(s)));

        // ── what to refit onto ──
        // The piece's own part goes only onto a size the player chose (checked above). A part it merely reaches — the
        // legs of a dress, with only a chest size chosen — follows the chosen one, as hands and feet always do: left
        // out, the hem would keep the old body's thighs over the new body's skin. See AutoRefitTargets.TargetFor.
        BodyOption? TargetFor(string slot) => targets.TargetFor(slot, primary);

        // ── an author's option sizing the chest and the legs together: one option for both refits ──
        var together = PlanPair(r, g, lead, targets, redirects, ownRecord, item, route, TargetFor);

        // Shoes and gloves keep their own feet and hands: only the legs or arms they reach are refitted. See KeepEnds.
        if (AutoRefitDecisions.LimbOf(primary) != null)
        {
            await RunKeepingEnds(new EndsJob(r, g, state, lead, targets, item, bytes, redirects, ownRecord, route,
                                             savePath, race, male, garment, bones, vanillaCat, TargetFor, clock, together),
                                 ct);
            return;
        }

        if (TargetFor(primary) is not { } target)
        {
            Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.NoSizeForRace.Fmt",
                    "[Proteus] {0} has no {1} size for {2}, so {3} was left as it is."),
                    lead.Name, SlotName(primary), ModelRace.Describe(race), item), problem: true);
            return;
        }

        // With the chest and legs on different bodies, whether the author's size is the size chosen depends on which
        // parts the piece reaches: asked once they are read (see below). One body asks it first, as it always did.
        if (WornSizeIsRight(r, ownRecord, primary, lead, target, targets, TargetFor, item)) return;
        bool mixedParts = !string.Equals(targets.DirOf("_top"), targets.DirOf("_dwn"), StringComparison.OrdinalIgnoreCase);
        if (!mixedParts
            && await SwitchToAuthorSize(r, g, item, redirects, ownRecord, route, lead, target, primary, race,
                                        state.Version, null, ct, together, targets))
            return;

        // ── a size of its own it cannot be remade from: another of its group, or left ──
        if (r.Untraced != null)
        {
            if (!await SwitchToExisting(r, g, item, redirects, ownRecord, state, lead, target, primary, race, savePath, targets,
                                        TargetFor, null, null, ct, together))
                LeftUntraced(r, item);
            return;
        }

        // ── what it was made on, and which other parts of that body it reaches ──
        var (source, otherFrom) = ReadSource(g, state, lead, vanillaCat, bytes, garment, bones, primary, race,
                                             isVanilla, item);
        ct.ThrowIfCancellationRequested();

        if (mixedParts)
        {
            // A dress reaching legs that go onto another body is not "the author's Rue M": that size fits its chest alone.
            if (targets.AuthorSizesPassedOver(primary, lead, source?.Dir, otherFrom.Keys))
                log.Information("[Proteus] auto refit: {0} reaches a part going onto another body; the author's own sizes "
                              + "are not looked at", item);
            else if (await SwitchToAuthorSize(r, g, item, redirects, ownRecord, route, lead, target, primary, race,
                                              state.Version, null, ct, together, targets))
                return;
        }

        // Not told: a size the mod already has for the body chosen is known by its record all the same.
        if ((source == null || source.Confidence == Confidence.NoBodyMesh || !AutoRefitDecisions.Proceed(source.Confidence))
            && await SwitchToExisting(r, g, item, redirects, ownRecord, state, lead, target, primary, race, savePath, targets,
                                      TargetFor, null, null, ct, together))
            return;
        if (source is not { } pick)
        {
            Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.Unsure.Fmt",
                    "[Proteus] Couldn't tell which body {0} was made for, so it was left as it is. You can refit it by "
                  + "hand with the Studio's Body size tool."), item), problem: true);
            return;
        }
        if (pick.Confidence == Confidence.NoBodyMesh)
        {
            Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.NoBodyMesh.Fmt",
                    "[Proteus] {0} carries no body skin to read its size from, so it was left as it is. You can refit "
                  + "it by hand with the Studio's Body size tool."), item), problem: true);
            return;
        }
        if (!AutoRefitDecisions.Proceed(pick.Confidence))
        {
            Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.Unsure.Fmt",
                    "[Proteus] Couldn't tell which body {0} was made for, so it was left as it is. You can refit it by "
                  + "hand with the Studio's Body size tool."), item), problem: true);
            return;
        }

        var sourceCat = pick.Dir == VanillaBodyCatalog.Key ? vanillaCat : state.Find(pick.Dir)!.Catalog;
        string sourceName = pick.Dir == VanillaBodyCatalog.Key ? Strings.Parts.RetargetFromVanilla
                          : state.Find(pick.Dir)?.Name ?? pick.Dir;
        log.Information("[Proteus] auto refit: {0} {1} made on {2} / {3} ({4}{5})", item, primary, sourceName,
                        pick.Option.Label, pick.Confidence, pick.FromCloth ? ", from cloth" : "");

        // ── the other parts of the body the garment reaches, each onto its chosen size, on its body (see PlanParts) ──
        var reachedFrom = new List<(string Slot, BodyOption From)>();
        foreach (string slot in AutoRefitDecisions.Slots)
        {
            if (slot == primary || !otherFrom.TryGetValue(slot, out string? fromRel)) continue;
            if (OptionByFile(sourceCat.For(slot, race), fromRel) is { } from) reachedFrom.Add((slot, from));
        }
        var parts = targets.PlanParts(primary, lead, target, pick.Dir, pick.Option, reachedFrom);
        var dropped = new List<string>();
        foreach (var left in parts.Left)
        {
            if (!left.Listed)
            {
                log.Debug("[Proteus] auto refit: {0} {1} left out: {2}", item, left.Slot, left.Why);
                continue;
            }
            log.Information("[Proteus] auto refit: {0} {1} left out: {2}", item, left.Slot, left.Why);
            dropped.Add(SlotName(left.Slot));
        }
        foreach (string slot in parts.KeptOnLead)
            log.Information("[Proteus] auto refit: {0} stays on {1}, the body it was made on; its {2} goes onto {1} with it "
                          + "rather than onto {3}", item, lead.Name, slot, targets.NameOf(slot));
        var bodyOf = parts.Others.ToDictionary(o => o.Slot, o => o.Body, StringComparer.Ordinal);
        bodyOf[primary] = lead;
        string OnDir(string slot) => bodyOf[slot].Dir;
        // Between body mods when any part of the garment goes onto another than it was made on — then the whole garment
        // is refitted that way, its parts swapped onto each one's body (see AutoRefitTargets.Across).
        bool across = parts.Across;

        if (parts.AlreadyFits)
        {
            if (await SwitchBackToSource(r, item, lead.Name, "it already fits", ct)) return;
            log.Information("[Proteus] auto refit: {0} already fits {1} / {2}", item, lead.Name, target.Label);
            Outcome(r, onTarget: true, pick, r.Worn.Rel);
            return;
        }
        // The size the mod already has for these very sizes, switched on rather than made again.
        if (await SwitchToExisting(r, g, item, redirects, ownRecord, state, lead, target, primary, race, savePath, targets,
                                   TargetFor, parts.Others.Select(o => (o.Slot, o.To, o.Body)).ToList(), pick, ct, together))
            return;
        var others = parts.Others.Select(o => (o.Slot, o.From, o.To)).ToList();

        BodyRetarget.BodyDraw? SourceMask(string slot)
            => RefitCore.MaskOf(pick.Dir, sourceCat, slot, OptionsOf(g.Settings, pick.Dir));
        BodyRetarget.BodyDraw? TargetMask(string slot)
        {
            // A part on a body of its own; the chest beneath, which is not one of them, on the chest's.
            var body = bodyOf.TryGetValue(slot, out var on) ? on : targets.Body(slot);
            return RefitCore.MaskOf(body?.Dir, body?.Catalog, slot, body == null ? null : OptionsOf(g.Settings, body.Dir),
                                    RefitCore.RaceNumber(race));
        }
        // What the new body's options switched, for the log: the chest a refit onto NIRÆ was fitted to.
        void Drawn(string slot, BodyOption onto, BodyRetarget.BodyDraw? draw, BodyRetarget.SlotPair pair)
        {
            if (draw is { AtrOff.Count: > 0 }
                && pair.TargetHidden?.Where(draw.AtrOff.Contains).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } off)
                log.Information("[Proteus] auto refit: {0} {1} onto \"{2}\": draws {3}; switched off {4}", item, slot,
                                onto.Label,
                                string.Join(", ", (pair.TargetSwitched ?? new HashSet<string>()).Order(StringComparer.Ordinal)),
                                string.Join(", ", off));
        }

        // ── where it goes ──
        if (WhereItGoes(r, g, lead, redirects, item, route) is not { } where) return;
        var (root, group, cutFrom) = where;
        if (together != null) cutFrom = together.Plan.CutFrom;

        string OptionFor(IEnumerable<(string Slot, BodyOption From, BodyOption To)> parts)
            => RefitCore.OptionName(new[] { (lead.Name, target.Label) }
                                        .Concat(parts.Select(p => (bodyOf[p.Slot].Name, p.To.Label))));

        // Sized together with other pieces in one of the author's single-choice groups: into the option another piece's
        // refit onto these sizes went into, so switching one on does not switch the other off. Worked out once: a part
        // left out below still goes into the option joined here.
        string option = OptionFor(others);
        string? joined = null;
        // Into the size the mod already had, switched on for the other piece: an option of its own would switch it off.
        bool intoExisting = false;
        if (root != null && RefitCore.IsSharedSingleGroup(redirects, ownRecord, group, RefitCore.SingleGroups(root))
            && SwitchedOnToJoin(r, g, root, group, savePath, ownRecord, targets, TargetFor) is { } on)
        {
            option = joined = on;
            intoExisting = true;
        }
        else if (together is { Plan: { Paired: true, Option: { } shared } })
            option = joined = shared;
        else if (root != null && RefitCore.IsSharedSingleGroup(redirects, ownRecord, group, RefitCore.SingleGroups(root))
                 && RefitCore.JoinOption(ownRecord, group, savePath, targets.ChosenFiles(primary, lead, target, parts.Placed),
                                         TargetsOf(primary, target, others), option) is { } join
                 && join != option)
            option = joined = join;

        // A legs garment whose waist lies over the belly: the chest beneath goes along for its shape (see
        // RefitCore.ChestBeneath) — never named in the option, only recorded. Not when its skin already reads the chest.
        // Onto the chest's own body, for its shape only: it never makes the legs a refit between bodies.
        BodyOption? chestBeneathTo = null;
        BodyRetarget.SlotPair chestBeneathPair = default;
        var chestTo = targets.Chosen("_top");
        string chestDir = targets.DirOf("_top");
        if (targets.Catalog("_top") is { } chestCat
            && RefitCore.WantsChestBeneath(primary, otherFrom.Keys, chestTo,
                                           across || !string.Equals(chestDir, pick.Dir, StringComparison.OrdinalIgnoreCase)))
        {
            void Note(string note) => log.Information("[Proteus] auto refit: {0}: {1}", item, note);
            if (RefitCore.ChestBeneathOf(garment, pick, race, state.List.Select(b => (b.Dir, b.Catalog)).ToList(),
                                         dir => dir == VanillaBodyCatalog.Key ? vanillaCat : state.Find(dir)?.Catalog,
                                         Note) is { } beneath
                && RefitCore.ChestBeneathPair(beneath, chestDir, chestCat, chestTo!, male,
                                              RefitCore.MaskOf(beneath.Dir, beneath.Catalog, "_top",
                                                               OptionsOf(g.Settings, beneath.Dir)),
                                              TargetMask("_top"), uvRemap, Note, out chestBeneathPair))
                chestBeneathTo = chestTo;
        }
        // A seam the garment shares with the other piece of a mod split at the waist, held where the author put it (see
        // RefitCore.SeamForGarment). A refit recorded before the seam was held is put back as it is, unless the player
        // asked for what they are wearing now — and then nothing is read for it.
        BodyRetarget.SharedSeam? sharedSeam = null;
        string? seamKey = null;
        bool compareSeam = false;
        // Nor for a group the player switched away from its refit: that piece is left as chosen below, unread.
        if (r.ModRoot != null && root != null && !route.Any && primary is "_top" or "_dwn"
            && (r.Forced || !ChoseOtherwise(g, root, group))
            && (r.Forced || RecordedEntry(root, group, option, savePath) is not { Seam: null }))
        {
            // A resolve that could not decide now (a file locked, the chest's body missing) compares nothing: an existing
            // refit is put back as it is rather than remade without the seam it holds.
            (sharedSeam, seamKey, compareSeam) = ResolveSharedSeam(r.ModRoot, g, state, vanillaCat, targets, redirects,
                                                                   ownRecord, garment, bytes, race, item);
        }
        if (await LetBeOrPutBack(r, g, root, group, option, savePath, cutFrom, item, lead.Name, ct,
                                 pick, chestBeneath: chestBeneathTo?.Rel, chestBeneathDir: chestDir,
                                 seam: compareSeam ? (seamKey, true) : null, intoExisting: intoExisting))
            return;

        // ── the refit ──
        string targetLabel = lead.Name + " — " + target.Label;
        Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.Start.Fmt",
                "[Proteus] Refitting {0} from {1} to {2}. It will be switched on when it is done."),
                item, sourceName + " — " + pick.Option.Label, targetLabel));
        current = current with { Message = string.Format(Strings.AutoRefit.WorkingFmt, item), Failed = false };

        string sourcePath = sourceCat.PathOf(pick.Option), targetPath = lead.Catalog.PathOf(target);
        var primaryDraw = TargetMask(primary)?.Onto(target);
        if (BodyRetarget.BuildPair(primary, sourcePath, targetPath, SlotName(primary), male, SourceMask(primary),
                                   primaryDraw, uvRemap, out var primaryPair) is { } refusal)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item,
                               refusal));
            return;
        }
        Drawn(primary, target, primaryDraw, primaryPair);
        var pairs = new List<BodyRetarget.SlotPair> { primaryPair };
        var kept = new List<(string Slot, BodyOption From, BodyOption To)>();
        // Every body the garment's skin may now be drawn by, the lead's first (see RefitCore.MatchSkinToBody).
        var targetPaths = new List<string> { targetPath };
        foreach (var other in others)
        {
            string otherPath = bodyOf[other.Slot].Catalog.PathOf(other.To);
            var otherDraw = TargetMask(other.Slot)?.Onto(other.To);
            if (BodyRetarget.BuildPair(other.Slot, sourceCat.PathOf(other.From), otherPath,
                                       SlotName(other.Slot), male, SourceMask(other.Slot), otherDraw,
                                       uvRemap, out var pair) is { } why)
            {
                log.Information("[Proteus] auto refit: {0} {1} left out: {2}", item, other.Slot, why);
                dropped.Add(SlotName(other.Slot));
                continue;
            }
            Drawn(other.Slot, other.To, otherDraw, pair);
            pairs.Add(pair);
            kept.Add(other);
            if (!string.Equals(OnDir(other.Slot), lead.Dir, StringComparison.OrdinalIgnoreCase))
                targetPaths.Add(otherPath);
        }
        if (chestBeneathTo != null) pairs.Add(chestBeneathPair);
        // A top whose cloth reaches over the hand takes the lead body's hands along, for where its cuff goes (see
        // RefitCore.HandsAlongPair) — never the worn hands, so it matches the Studio and the size set. Not recorded. Not
        // under a racial bake: the Studio's bent catalogs carry no hands, and every path makes the same refit.
        bool reachesHands = primary == "_top" && RefitCore.ClothReachesHands(garment, bytes);
        var handsAsked = RefitCore.AskedSlots(primary, others.Select(o => o.Slot), otherFrom.Keys);
        if (reachesHands && route.Any)
        {
            if (!handsAsked.Contains(RefitCore.HandsSlot))
                log.Information("[Proteus] auto refit: {0}: hands left out: a racial bake is refitted with the chest alone", item);
        }
        else if (reachesHands
            && RefitCore.HandsAlongPair(primary, true, handsAsked,
                                     pick.Dir, sourceCat, pick.Option, lead.Dir, lead.Catalog, target, race, male,
                                     SourceMask(RefitCore.HandsSlot),
                                     RefitCore.MaskOf(lead.Dir, lead.Catalog, RefitCore.HandsSlot,
                                                      OptionsOf(g.Settings, lead.Dir), RefitCore.RaceNumber(race)),
                                     uvRemap, note => log.Information("[Proteus] auto refit: {0}: {1}", item, note),
                                     out var handsPair, out _))
            pairs.Add(handsPair);
        option = joined ?? OptionFor(kept);
        ct.ThrowIfCancellationRequested();

        AssertOffFramework("the refit");
        // Whole skin, but for the game's own gear — see AutoRefitDecisions.SkinFor.
        bool gameGear = GameGear(r, redirects, ownRecord);
        if (gameGear)
            log.Information("[Proteus] auto refit: {0} is the game's own gear: hidden skin cut, cloth cleared of the body",
                            item);
        bool piercings = config.AutoRefitPiercings;
        log.Debug("[Proteus] auto refit: {0}: piercings {1}", item, piercings ? "carried" : "left out");
        bool pubes = CarryPubesNow;
        log.Debug("[Proteus] auto refit: {0}: pubes {1}", item, pubes ? "carried" : "left out");
        var plan = RefitCore.PlanRefit(garment, bytes, pairs, primary, across, gameGear, out var pieceNames,
                                       line => log.Debug("[Proteus] auto refit: {0}", line),
                                       line => log.Warning("[Proteus] auto refit: {0}", line),
                                       carryPiercings: piercings, carryPubes: pubes, sharedSeam: sharedSeam);
        if (sharedSeam != null)
            log.Information("[Proteus] auto refit: {0}: shared seam {1}", item,
                            plan.Report.SeamKept
                                ? $"held: {plan.Report.SeamPinnedNodes} positions ({plan.Report.SeamPinnedVertices} vertices) "
                                  + $"where the author put them ({sharedSeam.Label})"
                                : $"not held — {plan.Report.SeamDropped ?? "every seam place is kept whole, held or skin"}");
        plan = RefitCore.MatchSkinToBody(plan, sourcePath, targetPaths, uvRemap, male, log);
        // Up, the kept skin named like the body's; down, bent back into the drawn race — or not saved at all.
        var (finished, _, bentBack) = RefitCore.Finish(plan, route, g.Wearer, targetPaths, log);
        if (finished == null)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item,
                               bentBack));
            return;
        }
        plan = finished;
        ct.ThrowIfCancellationRequested();

        string labelFrom = RefitCore.LabelFrom(across ? sourceName : null,
                                               new[] { pick.Option.Label }.Concat(kept.Select(k => k.From.Label)));
        var refit = new BodyRetargetWriter.Refit(option, plan.Model, string.Join(" + ",
                                                     new[] { target.Label }.Concat(kept.Select(k => k.To.Label))),
                                                 Materials: plan.Materials);
        var recorded = TargetsOf(primary, target, kept, chestBeneathTo);
        var recordedOn = recorded.Keys.ToDictionary(k => k, k => k == RefitCore.ChestBeneathKey ? chestDir : OnDir(k),
                                                    StringComparer.Ordinal);
        if (await SaveAndWear(r, g, root, group, savePath, lead, labelFrom, refit, cutFrom, route, item, gameGear,
                              new BodyRetargetWriter.Provenance(pick.Dir, pick.Option.Rel, recorded,
                                                                AutoRefitTargets.BodiesOf(recordedOn, lead.Dir),
                                                                plan.Report.SeamKept || plan.Report.SeamDropped != null
                                                                    ? RefitCore.RecordedSeam(seamKey, plan.Report.SeamKept)
                                                                    : null,
                                                                GarmentRel: r.ModRoot != null ? r.Worn.Rel : null),
                              intoExisting)
            is not { } saved)
            return;
        string savedRoot = saved.Root;
        option = saved.Option;
        Outcome(r, onTarget: true, pick, RecordedFile(savedRoot, group, option, savePath));
        log.Information("[Proteus] auto refit: {0} {1} onto {2} in {3:F1}s (moved up to {4:F1} mm)", item, primary,
                        option, clock.Elapsed.TotalSeconds, plan.Report.WorstMove * 1000f);
        if (RefitCore.ReleasedLog(plan.Report, pieceNames) is { } released)
            log.Information("[Proteus] auto refit: {0}: let go of kept piece(s) that would sink moved whole: {1}", item,
                            released);

        string done = string.Format(ProteusLoc.Localize("Chat.AutoRefit.Done.Fmt",
                "[Proteus] {0} now fits {1}. Saved as \"{2}\" in {3} and switched on."),
                item, targetLabel, option, SavedIn(g, savedRoot, lead));
        var keptOn = parts.KeptOnLead.Where(s => kept.Any(k => k.Slot == s)).Select(SlotName).ToList();
        if (keptOn.Count > 0)
            done += " " + string.Format(ProteusLoc.Localize("Chat.AutoRefit.MixedKept.Fmt",
                        "It was made on {0}, so its {1} went onto {0} with it rather than onto the body chosen for the "
                      + "{1}."), lead.Name, string.Join(", ", keptOn));
        if (dropped.Count > 0)
            done += " " + string.Format(ProteusLoc.Localize("Chat.AutoRefit.PartsLeftOut.Fmt",
                        "These parts could not be refitted with it and kept their size: {0}."),
                        string.Join(", ", dropped));
        if (saved.Warning != null) done += " " + saved.Warning;
        Say(done);
        Finished(item, lead.Name);
    }

    /// <summary>
    /// The author's own size, when the mod already ships it, switched on instead of a refit.
    /// <para/>
    /// Farfalla offers "Rue M" beside "Neolithe XS", and its Rue M is Rue+'s Yiggle Medium exactly. Put on fresh, the
    /// shirt sits on its default — Neolithe XS — and refitting that to Yiggle Medium makes a copy of a size the author
    /// already made, worse than theirs; a refit that stopped short left the player in XS. Their own size is the answer.
    /// </summary>
    /// <param name="slot">The slot <paramref name="target"/> is a size of: the piece's own, or the legs a shoe is read on.</param>
    /// <param name="view">What of each size is compared — a shoe's leg without its kept foot (see
    /// <see cref="KeepEnds.Reading.LimbView"/>) — and the slot its comparison is cached under; null for whole models.</param>
    /// <returns>True when nothing more is to be done: the author's size is on, already was, or was switched away from.</returns>
    private async Task<bool> SwitchToAuthorSize(Request r, Gathered g, string item, List<PenumbraModMeta.Redirect> redirects,
                                                BodyRetargetWriter.Record? ownRecord, RacialModelBake.Route route,
                                                BodyModIndex.Entry targetMod, BodyOption target, string slot, string race,
                                                string bodiesVersion,
                                                (Func<byte[], ModelParts, ModelParts?> Of, string CacheSlot)? view,
                                                CancellationToken ct, PairContext? pair = null,
                                                AutoRefitTargets? targets = null)
    {
        if (r.ModRoot == null || !AutoRefitDecisions.AuthorSizesApply(r.ModRoot, route)
            || RefitCore.SwitchingGroup(redirects, r.Worn.GamePath, ownRecord?.OwnGroups, RefitCore.SingleGroups(r.ModRoot))
               is not { } sizeGroup)
            return false;
        // Its author's file unknown, only its own group may change: another's switched on would leave this size on too.
        if (r.Untraced != null && !string.Equals(r.Untraced.Group, sizeGroup, StringComparison.OrdinalIgnoreCase)) return false;

        // The author's sizes only: a refit Proteus saved here before is a copy of OURS, put back on — with its save
        // path and other parts checked — by the refit's own "made before" step, and must not be called the author's.
        var refitNames = new HashSet<string>(
            ownRecord?.Options.Where(e => string.Equals(ownRecord.GroupOf(e), sizeGroup, StringComparison.OrdinalIgnoreCase))
                              .Select(e => e.Name) ?? [],
            StringComparer.OrdinalIgnoreCase);
        var sizes = RefitCore.SizesOf(redirects, sizeGroup, r.Worn.GamePath, refitNames);
        string? wornSize = BodyRetargetWriter.OptionOfFile(redirects, r.Worn.Rel!, sizeGroup);
        if (AuthorSizeCached(r.ModRoot, sizeGroup, sizes, targetMod, target, slot, race, bodiesVersion, view)
            is not { } authored)
            return false;

        // An option sizing the chest and the legs together, both worn: only an option that is the size chosen for BOTH
        // may be switched on — one that fits this piece alone would switch the other's size off, and the other's job
        // would then switch it back. Otherwise this piece is refitted into the option both refits share.
        if (pair != null && RefitCore.PairMustFitAll(pair.Plan, pair.OtherWorn, pair.Group, sizeGroup))
        {
            string modRoot = r.ModRoot;
            string? both = RefitCore.AuthorOptionForPieces(
                redirects, sizeGroup, r.Worn.GamePath, authored, pair.Plan.PairPaths,
                (otherSlot, otherPath, otherSizes) => pair.TargetFor(otherSlot) is { } otherTarget
                    ? AuthorSizeCached(modRoot, sizeGroup, otherSizes, targets?.Body(otherSlot) ?? targetMod, otherTarget,
                                       otherSlot, BodySizeCatalog.RaceOf(otherPath) ?? race, bodiesVersion)
                    : null,
                refitNames, path => g.Drawn?.Contains(path) == true);
            if (both == null)
            {
                log.Information("[Proteus] auto refit: {0}: the author's \"{1}\" fits it but not the other piece's size "
                              + "chosen; refitted into \"{2}\" instead", item, authored, pair.Plan.Option ?? "");
                return false;
            }
            authored = both;
        }

        // Never at the cost of a worn piece set to None: this one is refitted instead.
        var none = await NoneGuardFor(r, r.ModRoot);
        if (r.Remake is { } ahead
            && SwitchBackWouldChange(none, r.ModRoot, ahead, (sizeGroup, authored, wornSize)) is { Count: > 0 } keptBack)
        {
            log.Information("[Proteus] auto refit: {0}: the author's \"{1}\" would change {2}, set to None; not switched on", item,
                            authored, string.Join(", ", keptBack));
            return false;
        }

        // A remake whose author's size is the body's: the group (and the refit's own group, when another) switched back
        // to that size, never the old refit left on (#122).
        if (r.Remake != null)
        {
            bool already = string.Equals(authored, wornSize, StringComparison.OrdinalIgnoreCase);
            return await SwitchBackToSource(r, item, targetMod.Name, already ? "it is the author's size" : "its author's sizes take it",
                                            ct, (sizeGroup, authored, wornSize));
        }

        // By file, not by name: two options carrying one model would name the worn one either way.
        if (string.Equals(authored, wornSize, StringComparison.OrdinalIgnoreCase)
            || sizes.Any(s => string.Equals(s.Option, authored, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(RefitCore.Normal(s.File), RefitCore.Normal(r.Worn.Rel!),
                                               StringComparison.OrdinalIgnoreCase)))
        {
            log.Information("[Proteus] auto refit: {0} is already the author's {1}, which is {2} / {3}", item,
                            authored, targetMod.Name, target.Label);
            Outcome(r, onTarget: true, OnTarget(targetMod, target));
            return true;
        }
        if (!r.Forced && ChoseOtherwise(g, r.ModRoot, sizeGroup))
        {
            log.Information("[Proteus] auto refit: {0} / {1} was switched away in this collection, left as chosen",
                            Path.GetFileName(r.ModRoot), sizeGroup);
            Outcome(r, onTarget: false, null);
            return true;
        }
        if (WouldChange(none, sizeGroup, ticked => RefitCore.SelectionFor(RefitCore.IsMulti(r.ModRoot, sizeGroup), authored,
                                                                          ticked, wornSize)) is { Count: > 0 } kept)
        {
            log.Information("[Proteus] auto refit: {0}: the author's \"{1}\" would change {2}, set to None; not switched on", item,
                            authored, string.Join(", ", kept));
            return false;
        }
        if (await Apply(r, r.ModRoot, sizeGroup, authored, wornSize, false, ct, authorSize: true) is { } offAuthor)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"),
                                  item, offAuthor));
            return true;
        }
        Outcome(r, onTarget: true, OnTarget(targetMod, target));
        Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.Author.Fmt",
                "[Proteus] {0} already comes in {1}; its own \"{2}\" is switched on."),
                item, targetMod.Name + " — " + target.Label, authored));
        Finished(item, targetMod.Name);
        return true;
    }

    /// <summary>
    /// The mod and group a refit of the worn piece is saved into, and the option it was cut from: the author's size
    /// group where the mod has one, a group of its own otherwise, and for the game's gear a mod of Proteus's own (Root
    /// null when that mod is yet to be made). Null when that mod is switched off in this collection — the player taking
    /// the refit off, which is why the game's own model is showing, not a piece newly put on.
    /// </summary>
    /// <param name="route">How it was baked: one baked up joins the group of ours already holding its path
    /// (<see cref="RefitCore.OwnGroupAt"/>) before a new one is named.</param>
    private (string? Root, string Group, string? CutFrom)? WhereItGoes(Request r, Gathered g, BodyModIndex.Entry targetMod,
                                                                       List<PenumbraModMeta.Redirect> redirects, string item,
                                                                       RacialModelBake.Route route)
    {
        if (r.ModRoot == null)
        {
            string? made = RefitModService.Find(g.ModsRoot, g.Vanilla!.Value.ItemName, targetMod.Name);
            string own = string.Format(Strings.Parts.RetargetGroupFmt, g.Vanilla.Value.Label);
            if (made != null && g.Settings != null && g.Settings.TryGetValue(Path.GetFileName(made), out var held)
                && !held.Enabled)
            {
                log.Information("[Proteus] auto refit: {0} is switched off in this collection, left off", made);
                return null;
            }
            return (made, own, null);
        }

        string root = r.ModRoot;
        var record = BodyRetargetWriter.ReadRecord(root);
        var model = redirects.FirstOrDefault(d => RefitCore.Normal(d.File) == RefitCore.Normal(r.Worn.Rel!)
                                                 && string.Equals(d.GamePath, r.Worn.GamePath,
                                                                  StringComparison.OrdinalIgnoreCase));
        var single = RefitCore.SingleGroups(root);
        string group = RefitCore.SwitchingGroup(redirects, r.Worn.GamePath, record?.OwnGroups, single,
                                                r.Worn.Rel, RefitCore.MultiGroups(root))
                    ?? RefitCore.OwnGroupAt(record, route, r.Worn.GamePath, single)
                    ?? string.Format(Strings.Parts.RetargetGroupFmt,
                                     model.GamePath != null ? Gui.PartsPanel.ModelLabel(model) : item);
        return (root, group, BodyRetargetWriter.OptionOfFile(redirects, r.Worn.Rel!, group));
    }

    /// <summary>
    /// A refit's option and cut-from as <see cref="RefitCore.PlanOption"/> decides them, for a mod's piece.
    /// </summary>
    /// <param name="Group">The group the refit goes into.</param>
    /// <param name="OtherWorn">The other piece of a pair option is being worn too.</param>
    /// <param name="TargetFor">The size each slot is refitted onto.</param>
    private sealed record PairContext(RefitCore.PairPlan Plan, string Group, bool OtherWorn,
                                      Func<string, BodyOption?> TargetFor);

    /// <summary>
    /// Where the refit of a mod's piece goes and is cut from, worked out before the author's sizes are looked at — which
    /// in an option sizing the chest and the legs together must think of both. Null for the game's own gear, which is
    /// never in an author's group, and keeps its order: see <see cref="WhereItGoes"/>.
    /// </summary>
    private PairContext? PlanPair(Request r, Gathered g, BodyModIndex.Entry targetMod, AutoRefitTargets targets,
                                  List<PenumbraModMeta.Redirect> redirects, BodyRetargetWriter.Record? ownRecord,
                                  string item, RacialModelBake.Route route, Func<string, BodyOption?> targetFor)
    {
        if (r.ModRoot == null || r.Worn.Rel == null) return null;
        if (WhereItGoes(r, g, targetMod, redirects, item, route) is not { Root: { } root } where) return null;
        string group = where.Group;
        var selected = OptionsOf(g.Settings, Path.GetFileName(root))?
                       .FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value;
        bool single = RefitCore.SingleGroups(root).Contains(group, StringComparer.OrdinalIgnoreCase);
        var plan = RefitCore.PlanOption(redirects, ownRecord, group, single, selected, r.Worn.GamePath, r.Worn.Rel,
                                        targets.NameOf,
                                        slot => slot switch
                                        {
                                            "_top" => g.Preference.Chest != null,
                                            "_dwn" => g.Preference.Legs != null,
                                            _ => false,
                                        },
                                        targetFor);
        if (plan.Note != null) log.Information("[Proteus] auto refit: {0}: {1}", item, plan.Note);
        bool otherWorn = RefitCore.OtherPieceWorn(plan.PairPaths, r.Worn.GamePath, g.Drawn);
        if (plan.Paired)
            log.Information("[Proteus] auto refit: {0}: \"{1}\" / \"{2}\" sizes the chest and the legs together; its refits "
                          + "go into \"{3}\"{4}", item, group, plan.CutFrom ?? "", plan.Option ?? "",
                            otherWorn ? ", the other piece worn too" : "");
        return new PairContext(plan, group, otherWorn, targetFor);
    }

    /// <summary>
    /// Before any refit is worked out: the player switched away from a refit in this group — "Original", or one of the
    /// author's sizes, which reads as the piece newly put on and must not be undone — or this very option was made
    /// before and is still there, and is put back on.
    /// </summary>
    /// <param name="source">What the refit would be made from now (see <see cref="Existing"/>); null for no check.</param>
    /// <param name="layers">The other piece of its outfit it would be kept outside now (see <see cref="Existing"/>);
    /// null for none.</param>
    /// <param name="chestBeneath">The chest beneath a legs garment's waist it would be refitted along with now (see
    /// <see cref="Existing"/>); null for none.</param>
    /// <returns>True when nothing more is to be done.</returns>
    /// <param name="chestBeneathDir">The body <paramref name="chestBeneath"/> is of; null takes the refit's own.</param>
    /// <param name="end">The hands or feet a glove or shoe rides on now (see <see cref="SameEnd"/>); null for plainly
    /// matched on the arms' or legs' body.</param>
    /// <param name="intoExisting">The option is a size the mod already had, joined (see <see cref="SwitchedOnToJoin"/>).</param>
    private async Task<bool> LetBeOrPutBack(Request r, Gathered g, string? root, string group, string option,
                                            string savePath, string? cutFrom, string item, string body,
                                            CancellationToken ct, AutoRefitDecisions.Pick? source = null,
                                            IReadOnlyDictionary<string, string>? layers = null,
                                            string? chestBeneath = null, string? chestBeneathDir = null,
                                            (string Key, string Dir, string Rel)? end = null,
                                            (string? Key, bool Compare)? seam = null, bool intoExisting = false)
    {
        if (!r.Forced && root != null && ChoseOtherwise(g, root, group))
        {
            log.Information("[Proteus] auto refit: {0} / {1} was switched away from its refit in this collection, left as "
                          + "chosen", Path.GetFileName(root), group);
            Outcome(r, onTarget: false, null);
            return true;
        }
        if (root == null) return false;
        string modRoot = root;
        string? alsoOff = r.Remake is { } remake && string.Equals(remake.Group, group, StringComparison.OrdinalIgnoreCase)
            ? remake.OwnOption : null;
        // Asked before any refit is worked out or saved: left, and said, when it would change a worn piece set to None.
        async Task<bool> HeldByNone(bool saving)
            => await NoneGuardFor(r, modRoot) is { } none
               && LeftForNone(r, Path.GetFileName(modRoot), group, option, none,
                              WouldChange(none, group, ticked => RefitCore.SelectionFor(RefitCore.IsMulti(modRoot, group), option,
                                                                                        ticked, cutFrom, alsoOff),
                                          saving ? (option, cutFrom) : null));
        (string, string)? from = source == null ? null : (source.Dir, source.Option.Rel);
        // A size made by hand has the refit's name and is not this refit: an automatic one is saved beside it under a name
        // of its own (RefitCore.AutomaticName), and looked for there. One made by hand from another file on the same size is
        // of another garment, asked for or not: it would turn a cropped coat long.
        string free = RefitCore.AutomaticName(BodyRetargetWriter.ReadRecord(root), group, option, savePath);
        if (free != option
            && (!Existing(root, group, option, savePath, from, layers, r.Forced, chestBeneath, chestBeneathDir, end, seam)
                || (r.ModRoot != null
                    && !SameGarment(RecordedEntry(root, group, option, savePath), r.Worn.Rel, forced: true))))
            option = free;
        if (!Existing(root, group, option, savePath, from, layers, r.Forced, chestBeneath, chestBeneathDir, end, seam))
        {
            if (seam is { Compare: true } && Existing(root, group, option, savePath, from, layers, r.Forced, chestBeneath,
                                                      chestBeneathDir, end))
            {
                log.Information("[Proteus] auto refit: {0}: \"{1}\" was made with another seam held at the waist than "
                              + "now; making it again", item, option);
                return await HeldByNone(saving: true);
            }
            if (from != null && !Existing(root, group, option, savePath, from) && Existing(root, group, option, savePath))
                log.Information("[Proteus] auto refit: {0}: \"{1}\" was made from another size; making it again", item,
                                option);
            else if (Existing(root, group, option, savePath, from))
                log.Information("[Proteus] auto refit: {0}: \"{1}\" was made for another piece, chest, hands or feet "
                              + "beside it than now; making it again", item, option);
            return await HeldByNone(saving: true);
        }
        // Forced, a refit made from another of the author's files than the one worn now is made again (#122, ND-5):
        // option names carry only the target, so Cropped's refit would otherwise put Long's back on.
        if (r.Forced && r.ModRoot != null && !SameGarment(RecordedEntry(root, group, option, savePath), r.Worn.Rel, r.Forced))
        {
            log.Information("[Proteus] auto refit: {0}: {1} was made from another of the author's files; making it again",
                            item, option);
            return await HeldByNone(saving: true);
        }

        if (await HeldByNone(saving: false)) return true;
        // A size made by hand is switched on, never ours to take out again: undo switches it back (see AuthorSwitchedOn).
        bool byHand = intoExisting || RecordedEntry(root, group, option, savePath) is { Auto: false };
        if (await Apply(r, root, group, option, cutFrom, r.ModRoot == null, ct, authorSize: byHand, alsoOff: alsoOff) is { } offExisting)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"),
                                  item, offExisting));
            return true;
        }
        Outcome(r, onTarget: true, source, RecordedFile(root, group, option, savePath));
        Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.Existing.Fmt",
                "[Proteus] {0} was already refitted to {1}; that size is switched on."), item, option));
        Finished(item, body);
        return true;
    }

    /// <summary>
    /// Save <paramref name="refit"/> into the mod and switch it on, making the mod first for the game's gear — only now
    /// that there is something to put in it.
    /// </summary>
    /// <param name="fromGame">The garment is the game's own (see <see cref="BodyRetargetWriter.Entry.FromGame"/>).</param>
    /// <param name="provenance">What the refit was made from and onto, for the record (see
    /// <see cref="BodyRetargetWriter.Entry.SourceDir"/>).</param>
    /// <param name="intoExisting">The option is a size the mod already had, joined: it stays remembered as one.</param>
    /// <returns>The mod it was saved into, the option it was saved as (see <see cref="RefitCore.AutomaticName"/>), with the
    /// save's warning if it had one; null when it failed, which the player has been told.</returns>
    private async Task<(string Root, string Option, string? Warning)?> SaveAndWear(Request r, Gathered g, string? root, string group, string savePath,
                                            BodyModIndex.Entry targetMod, string labelFrom, BodyRetargetWriter.Refit refit,
                                            string? cutFrom, RacialModelBake.Route route, string item, bool fromGame,
                                            BodyRetargetWriter.Provenance? provenance, bool intoExisting = false)
    {
        bool isVanilla = r.ModRoot == null;
        if (root == null)
        {
            var made = await OnFramework(() => refitMods.Ensure(g.Vanilla!.Value.ItemName, targetMod.Name,
                                                                    folder: RefitModService.OwnModsFolder));
            if (!made.Ok)
            {
                Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item,
                                   made.Message));
                return null;
            }
            root = made.Root;
        }

        // Never over a size made by hand.
        refit = refit with { Option = RefitCore.AutomaticName(BodyRetargetWriter.ReadRecord(root), group, refit.Option, savePath) };
        List<object>? manipulations = route.Eqdp(savePath) is { } eqdp ? [eqdp] : null;
        var outcome = BodyRetargetWriter.Save(root, group, savePath, targetMod.Dir, labelFrom, [refit], cutFrom,
                                              manipulations, auto: true, fromGame: fromGame, provenance: provenance,
                                              retireBrushTo: SizeSetLaunch.RetiredBrushFolder(dataDir, root));
        if (!outcome.Ok)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item,
                               outcome.Message));
            return null;
        }
        // Said at once: it holds whether or not the size can then be switched on.
        if (outcome.Warning is { } warning) Chat("[Proteus] " + warning, problem: true);
        // Every refit's write into a mod comes through here: the one place the test harness hears of it.
        HarnessNoteRefit(targetMod.Dir);

        if (await Apply(r, root, group, refit.Option, cutFrom, isVanilla, CancellationToken.None, authorSize: intoExisting,
                        alsoOff: r.Remake is { } remade && string.Equals(remade.Group, group, StringComparison.OrdinalIgnoreCase)
                            ? remade.OwnOption : null) is { } off)
        {
            // Saved, so the size is there to pick by hand; but it is not on, and must not be reported as worn.
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item,
                                  off));
            return null;
        }
        return (root, refit.Option, outcome.Warning);
    }

    /// <summary>The target body's file per part a refit goes onto: its own, then each other part's — and the chest
    /// beneath a legs garment's waist, refitted along for its shape (see <see cref="RefitCore.ChestBeneath"/>).</summary>
    internal static Dictionary<string, string> TargetsOf(string slot, BodyOption target,
                                                         IEnumerable<(string Slot, BodyOption From, BodyOption To)> others,
                                                         BodyOption? chestBeneath = null)
    {
        var targets = new Dictionary<string, string>(StringComparer.Ordinal) { [slot] = target.Rel };
        foreach (var other in others) targets[other.Slot] = other.To.Rel;
        if (chestBeneath != null) targets[RefitCore.ChestBeneathKey] = chestBeneath.Rel;
        return targets;
    }

    /// <summary>What chat calls the mod a refit was saved into.</summary>
    private static string SavedIn(Gathered g, string root, BodyModIndex.Entry targetMod)
        => g.Vanilla is { } vanilla ? RefitModService.NameFor(vanilla.ItemName, targetMod.Name)
         : g.Mods.TryGetValue(Path.GetFileName(root), out string? modName) && modName.Length > 0 ? modName
         : Path.GetFileName(root);

    private static PenumbraBridge.ModSettingsSnapshot? SettingsOf(
        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? settings, string? modDir)
        => modDir != null && settings != null && settings.TryGetValue(modDir, out var s) ? s : null;

    /// <summary>A read-only settings view as the gathered dictionary type (the same instance when it already is one).</summary>
    private static Dictionary<string, PenumbraBridge.ModSettingsSnapshot>? AsDictionary(
        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? d)
        => d == null ? null : d as Dictionary<string, PenumbraBridge.ModSettingsSnapshot>
                              ?? new Dictionary<string, PenumbraBridge.ModSettingsSnapshot>(d, StringComparer.OrdinalIgnoreCase);

    /// <summary>Collect what only the framework thread may read. Null when there is nothing to do after all.</summary>
    private Gathered? Gather(Request r)
    {
        if (!Enabled || disposed) return null;
        if (!config.AutoRefitByCollection.TryGetValue(r.Collection.ToString("D"), out var pref) || !pref.HasAnyBody())
            return null;
        // Set to None while the piece was queued.
        if (AutoRefitDecisions.LeftByNone(pref, r.Slot)) return null;
        if (penumbra.GetAllMods() is not { } mods || penumbra.GetModDirectory() is not { } modsRoot) return null;

        var settings = penumbra.GetCollectionModSettings(r.Collection, ignoreTemporary: false);
        // Read again beneath the temporary settings only when some mod has one: every mod's settings are one call, and
        // not a cheap one.
        // A failed second call falls back to the first rather than reading every body mod as switched off.
        var permanent = settings != null && settings.Values.Any(s => s.Temporary)
            ? penumbra.GetCollectionModSettings(r.Collection, ignoreTemporary: true) ?? settings
            : settings;
        // A remake judges the author's selection, not the refit's (#122): pairs and the author gates see the group as if
        // switched back. Replace-only, so a slot no longer drawing the refit is read as it is.
        if (r.Remake is { } remake && r.Worn.ModDir is { } remakeDir)
        {
            settings = AsDictionary(AutoRefitDecisions.AsSwitchedBack(settings, remakeDir, remake));
            permanent = AsDictionary(AutoRefitDecisions.AsSwitchedBack(permanent, remakeDir, remake));
        }

        RacialModelBake.Wearer? wearer = null;
        if (LiveCharacter.PlayerSkeleton(Plugin.ObjectTable) is { } skeleton)
        {
            if (!pbdTried)
            {
                pbdTried = true;
                pbd = LiveCharacter.LoadPbd(penumbra, Plugin.DataManager, log);
            }
            if (pbd != null) wearer = new RacialModelBake.Wearer(skeleton.GenderRace, skeleton.Parents, pbd);
        }

        byte[]? vanillaBytes = null;
        VanillaPick? vanilla = null;
        if (r.ModRoot == null)
        {
            itemNames ??= ItemNames.Lookup(Plugin.DataManager, log);
            vanilla = VanillaPick.From(r.Worn.GamePath, itemNames);
            if (vanilla is not { Refittable: true }) return null;
            vanillaBytes = readGameFile(r.Worn.GamePath);
        }

        // A body piece's file, read again: see AutoRefitDecisions.Reresolved. Never an accessory's — the second skin's
        // host is drawn from Proteus's own mod, which this would read as another mod.
        (Worn, string?, string?)? now = null;
        if (!AutoRefitDecisions.IsAccessory(r.Slot))
        {
            var (worn, resolved, root, _) = Resolve(r.Worn.GamePath, modsRoot);
            now = (worn, resolved, root);
        }
        var drawn = penumbra.GetActivePlayerModelPaths() is { } models
            ? new HashSet<string>(models, StringComparer.OrdinalIgnoreCase)
            : null;
        // A copy for the worker: the framework thread changes the live sets in place (Apply, UndoWorn).
        return new Gathered(pref.Copy(), mods, modsRoot, settings, wearer, vanillaBytes, vanilla, permanent, now, drawn,
                            GameBodyRaces(r.Worn.GamePath));
    }

    /// <summary>
    /// The races down the same-sex fall-through from a racial piece's own that the game ships bodies of — read through
    /// the game, so here on the framework thread. Nothing is read for a piece already of a shared shape.
    /// </summary>
    private HashSet<string> GameBodyRaces(string gamePath)
    {
        var races = new HashSet<string>(StringComparer.Ordinal);
        ushort drawn = ModelSkinReader.RaceOf(gamePath);
        if (drawn / 100 is < 1 or > 18 || ModelRace.IsSharedShape($"{drawn:D4}")) return races;
        foreach (ushort race in RacialModelBake.SameSexLine(drawn).Prepend(drawn))
        {
            string code = $"{race:D4}";
            if (VanillaBodyCatalog.Read(code, readGameFile).IsBody) races.Add(code);
        }
        return races;
    }

    /// <summary>
    /// What a garment in <paramref name="slot"/> was made on, and the size of each other part of that body it reaches —
    /// read once and kept in the detection cache. One reading for every caller: a glove sized by the top beside it in the
    /// same option (<see cref="SiblingPiece"/>) reads that top here, under the very key the top's own refit reads it
    /// under, so whichever comes first the other finds it, other parts and all.
    /// </summary>
    private (AutoRefitDecisions.Pick? Source, Dictionary<string, string> Others) ReadSource(
        Gathered g, BodyModIndex.State state, BodyModIndex.Entry targetMod, BodySizeCatalog vanillaCat, byte[] bytes,
        ModelParts garment, IReadOnlySet<string> bones, string slot, string race, bool isVanilla, string item)
    {
        BodySizeCatalog? CatalogOf(string dir) => dir == VanillaBodyCatalog.Key ? vanillaCat : state.Find(dir)?.Catalog;
        string cacheKey = SourceCacheKey(bytes, slot, race, targetMod.Dir,
                                         DetectionCache.BodiesOf(state.Version, EnabledBodies(g, state),
                                                                 VanillaPrint(vanillaCat, slot, race)));
        if (detections.TryGet(cacheKey) is { } hit && Restore(hit, slot, race, CatalogOf) is { } restored)
        {
            log.Information("[Proteus] auto refit: {0} read before ({1}), not read again", item, hit.Confidence);
            return (restored.Pick, hit.Others);
        }

        AssertOffFramework("reading the garment");
        var source = isVanilla
            ? VanillaSource(vanillaCat, slot, race)
            : DetectAcross(garment, bones, slot, race, targetMod, state.List, vanillaCat, g.Permanent);
        var otherFrom = source is { } found && AutoRefitDecisions.Proceed(found.Confidence) && CatalogOf(found.Dir) is { } from
            ? OtherParts(garment, slot, race, found, from,
                         (s, options) => BodySizeMatch.Rank(garment, options, from.PathOf, bones,
                                                            hem: RefitCore.HemReading(slot, s)))
            : new Dictionary<string, string>(StringComparer.Ordinal);
        detections.Put(cacheKey, new DetectionCache.Entry(source?.Dir ?? "", source?.Option.Rel ?? "",
                                                           source?.Confidence ?? Confidence.Ambiguous,
                                                           source?.FromCloth ?? false, otherFrom));
        return (source, otherFrom);
    }

    /// <summary>
    /// The slot and race a piece drawn at <paramref name="gamePath"/>, not baked, is read in — the walk's slot (see
    /// <see cref="DrawnModelPaths.EquippedPartModelsFromModels"/>) and the path's race. One answer for a piece's own refit
    /// and for a glove reading it as its sibling, so both read it under one cache key. Null slot for no body part.
    /// </summary>
    internal static (string? Slot, string Race) ReadAs(string gamePath)
        => (DrawnModelPaths.EquippedPartModelsFromModels([gamePath]).Keys.Select(s => "_" + s).FirstOrDefault(),
            BodySizeCatalog.RaceOf(gamePath) ?? "0201");

    /// <summary>The detection cache's key for a garment read in <paramref name="slot"/> — see
    /// <see cref="DetectionCache.KeyOf"/>.</summary>
    internal static string SourceCacheKey(byte[] bytes, string slot, string race, string targetDir, string bodies)
        => DetectionCache.KeyOf(bytes, slot, race, targetDir, bodies);

    /// <summary>
    /// The body mods switched on in the collection's own choice — beneath any design's temporary setting, which comes and
    /// goes with every design; counted, it would make each design change read every garment again. The detection's ties
    /// read the same.
    /// </summary>
    private static IEnumerable<string> EnabledBodies(Gathered g, BodyModIndex.State state)
        => state.List.Where(b => g.Permanent != null && g.Permanent.TryGetValue(b.Dir, out var s) && s.Enabled
                                 && !s.Temporary)
                     .Select(b => b.Dir);

    /// <summary>
    /// The size, per other body part the garment reaches, of the body it was made on — the legs of a dress beside its
    /// chest — by file. A part goes in only where its ranking agrees with the garment's own size (see
    /// <see cref="AutoRefitDecisions.AcceptOther"/>).
    /// </summary>
    /// <param name="rank">The garment ranked against one part's sizes; a test passes its own.</param>
    internal static Dictionary<string, string> OtherParts(ModelParts garment, string slot, string race,
                                                          AutoRefitDecisions.Pick source, BodySizeCatalog from,
                                                          Func<string, IReadOnlyList<BodyOption>, BodySizeMatch.Ranking> rank)
    {
        var otherFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string other in AutoRefitDecisions.Slots)
        {
            if (other == slot || from.For(other, race).Count == 0) continue;
            var ranking = rank(other, from.For(other, race));
            if (AutoRefitDecisions.AcceptOther(ranking, source.Option)) otherFrom[other] = ranking.Best!.Value.Option.Rel;
        }
        return otherFrom;
    }

    /// <summary>
    /// The body mod — and which of its sizes — the garment was made on, searched over every installed body mod and the
    /// game's own body: the preferred mod first, the game's body last. See <see cref="RefitCore.DetectSource"/>.
    /// </summary>
    private AutoRefitDecisions.Pick? DetectAcross(ModelParts garment, IReadOnlySet<string> bones, string slot, string race,
                                                  BodyModIndex.Entry targetMod, IReadOnlyList<BodyModIndex.Entry> bodies,
                                                  BodySizeCatalog vanilla,
                                                  IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? settings)
    {
        var order = RefitCore.SearchOrder(targetMod.Dir, targetMod.Catalog, bodies.Select(b => (b.Dir, b.Catalog)), vanilla);

        // The collection's own settings (Gathered.Permanent), as the cache key counts them: a design's temporary setting
        // is not the collection's, and a reading tied by it would be filed under a key that does not record it. A
        // temporary one is left out too, for when the permanent read failed and these are the effective settings.
        return RefitCore.DetectSource(garment, bones, slot, race, order, targetMod.Dir,
                                      dir => settings != null && settings.TryGetValue(dir, out var s) && s.Enabled
                                             && !s.Temporary,
                                      note => log.Information("[Proteus] auto refit: {0}", note));
    }

    /// <summary>The game's own body's fingerprint per extracted file, hashed once a session: a game patch changes it.</summary>
    private readonly ConcurrentDictionary<string, string> vanillaPrints = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A fingerprint of the game's own body in <paramref name="slot"/> at <paramref name="race"/> — a candidate for every
    /// garment, and the source of every piece of the game's gear — so a patch that reshapes it reads garments again.
    /// "" when the game has no body there.
    /// </summary>
    private string VanillaPrint(BodySizeCatalog vanilla, string slot, string race)
    {
        if (vanilla.For(slot, race).FirstOrDefault() is not { } body) return "";
        string path = vanilla.PathOf(body);
        return vanillaPrints.GetOrAdd(path, p =>
        {
            try { return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))[..16]; }
            catch (Exception) { return ""; }
        });
    }

    /// <summary>
    /// <see cref="AuthorSize"/>, kept with the garment readings: it reads every size the group offers, and a pack-made
    /// garment offers thirty, so a piece put on again must not read them all again. Keyed by each option's file as it
    /// stands on disk (name, length, time written), so an author's update or a size added changes the key, and by the
    /// installed bodies' version, which changes with any edit to the body the sizes are compared against.
    /// </summary>
    /// <param name="view">See <see cref="SwitchToAuthorSize"/>.</param>
    private string? AuthorSizeCached(string modRoot, string group, IReadOnlyList<(string Option, string File)> sizes,
                                     BodyModIndex.Entry targetMod, BodyOption target, string slot, string race,
                                     string bodiesVersion,
                                     (Func<byte[], ModelParts, ModelParts?> Of, string CacheSlot)? view = null)
    {
        var files = new System.Text.StringBuilder();
        foreach (var (option, file) in sizes.OrderBy(s => s.Option, StringComparer.Ordinal))
        {
            var info = new FileInfo(BodySizeCatalog.ResolveCaseInsensitive(modRoot, file));
            files.Append(option).Append('|').Append(RefitCore.Normal(file)).Append('|')
                 .Append(info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "-").Append('\n');
        }
        string key = "author|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                                     System.Text.Encoding.UTF8.GetBytes(files.ToString())))
                   + $"|{Path.GetFileName(modRoot).ToLowerInvariant()}|{group}|{view?.CacheSlot ?? slot}|{race}"
                   + $"|{targetMod.Dir.ToLowerInvariant()}|{RefitCore.Normal(target.Rel)}|{bodiesVersion}";
        // An entry's Rel is the author's option, or "" for none.
        if (detections.TryGet(key) is { } hit) return hit.Rel.Length > 0 ? hit.Rel : null;

        AssertOffFramework("reading the author's sizes");
        string? found = AuthorSize(modRoot, sizes, targetMod.Catalog, target, slot, race, view?.Of);
        detections.Put(key, new DetectionCache.Entry(targetMod.Dir, found ?? "",
                                                     found != null ? Confidence.Exact : Confidence.Ambiguous, false, []));
        return found;
    }

    /// <summary>
    /// The author's own option in a size group whose model IS <paramref name="target"/> — the body skin it carries a
    /// copy of that size, not merely near it — or null when none is.
    /// <para/>
    /// Cheap first: every option's share of skin points lying exactly on the target body (see
    /// <see cref="BodySizeMatch.Shared"/>; the other sizes of one body share their arms and back, so only the very size
    /// reaches <see cref="BodySizeMatch.Exact"/>). Then the best is ranked against the target mod's sizes as the Studio
    /// ranks them, and must come out an exact copy of that very size.
    /// </summary>
    /// <param name="view">What of each size's model is compared, from its bytes and parts: a shoe's leg without its kept
    /// foot, which on a heeled shoe lies on no body and holds the share of the rest below <see cref="BodySizeMatch.Exact"/>.
    /// Null compares whole models. A size it gives nothing for — a model whose rig cannot be read, so its foot cannot be
    /// told from its leg — is not compared at all.</param>
    internal static string? AuthorSize(string modRoot, IReadOnlyList<(string Option, string File)> sizes,
                                       BodySizeCatalog targetCat, BodyOption target, string slot, string race,
                                       Func<byte[], ModelParts, ModelParts?>? view = null)
    {
        string targetPath = targetCat.PathOf(target);
        using var reading = BodySizeMatch.BeginReading();
        float bestShare = 0f;
        string? best = null;
        ModelParts? bestModel = null;
        byte[]? bestBytes = null;
        foreach (var (option, file) in sizes)
        {
            string path = BodySizeCatalog.ResolveCaseInsensitive(modRoot, file);
            if (!File.Exists(path)) continue;
            var bytes = File.ReadAllBytes(path);
            if (ModelPartReader.Read(bytes) is not { } read) continue;
            if ((view == null ? read : view(bytes, read)) is not { } model) continue;   // no leg part to compare
            float share = BodySizeMatch.Shared(BodySizeMatch.ProbeKeys(model), targetPath, out _);
            if (share <= bestShare) continue;
            (bestShare, best, bestModel, bestBytes) = (share, option, model, bytes);
        }
        // Seen through a view, part of what is compared lies on another slot's body — a shoe's shin is on the feet
        // model, under the legs' hem — and never reaches the share a whole copy would; the ranking below, which reads
        // only where the bodies are, still has to call it an exact copy of that very size.
        if (best == null || bestShare < (view == null ? BodySizeMatch.Exact : 0f) || bestShare <= 0f) return null;

        var bones = new HashSet<string>(SecondSkinWriter.Parse(bestBytes!).BoneNames, StringComparer.Ordinal);
        var ranking = BodySizeMatch.Rank(bestModel!, targetCat.For(slot, race), targetCat.PathOf, bones);
        return ranking.Confidence == Confidence.Exact && ranking.Best is { } top && IsTargetModel(top.Option, target)
            ? best
            : null;
    }

    /// <summary>Whether the size a ranking names is <paramref name="target"/>'s model. By model file: a ranking names a
    /// chest model by its first chest (<see cref="BodySizeCatalog.IsShape"/>), whichever chest is the target.</summary>
    internal static bool IsTargetModel(BodyOption ranked, BodyOption target)
        => RefitCore.Normal(BodySizeCatalog.FileOf(ranked.Rel)) == RefitCore.Normal(BodySizeCatalog.FileOf(target.Rel));

    /// <summary>A cached reading, as it was. Its pick is null when the garment could not be read.</summary>
    private sealed record Restored(AutoRefitDecisions.Pick? Pick);

    /// <summary>
    /// A cached reading turned back into the body option it names — or null when the bodies installed now no longer
    /// have it (the key moves with every body mod change, so this is a belt to those braces), which reads the garment
    /// again.
    /// </summary>
    private static Restored? Restore(DetectionCache.Entry hit, string slot, string race,
                                     Func<string, BodySizeCatalog?> catalogOf)
    {
        if (hit.Dir.Length == 0) return new Restored(null);
        if (catalogOf(hit.Dir) is not { } catalog || OptionByFile(catalog.For(slot, race), hit.Rel) is not { } option)
            return null;
        return new Restored(new AutoRefitDecisions.Pick(hit.Dir, option, hit.Confidence, hit.FromCloth));
    }

    /// <summary>The option whose model is <paramref name="rel"/>, slashes and case as Penumbra treats them.</summary>
    private static BodyOption? OptionByFile(IReadOnlyList<BodyOption> options, string rel)
    {
        string want = RefitCore.Normal(rel);
        return options.FirstOrDefault(o => RefitCore.Normal(o.Rel) == want);
    }

    /// <summary>Whether the worn piece is the game's own garment — see <see cref="AutoRefitDecisions.IsGameGear"/>.</summary>
    private static bool GameGear(Request r, IReadOnlyList<PenumbraModMeta.Redirect> redirects,
                                 BodyRetargetWriter.Record? record)
        => AutoRefitDecisions.IsGameGear(r.ModRoot, r.Worn.GamePath, redirects, record,
                                         r.ModRoot != null && RefitModService.IsMadeByProteus(r.ModRoot));

    /// <summary>The game's own gear is made on the game's own body: one size, no search.</summary>
    private static AutoRefitDecisions.Pick? VanillaSource(BodySizeCatalog vanilla, string slot, string race)
        => KeepEnds.VanillaPick(vanilla, slot, race);

    /// <summary>See <see cref="AutoRefitDecisions.ChoseOtherwise"/>: read from the collection's settings as gathered.</summary>
    private static bool ChoseOtherwise(Gathered g, string root, string group)
    {
        string dir = Path.GetFileName(root);
        bool before = g.Preference.SwitchedOn.Contains(AutoRefitDecisions.GroupKey(dir, group));
        var ticked = g.Settings != null && g.Settings.TryGetValue(dir, out var s)
            ? s.Options.FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value
            : null;
        var record = BodyRetargetWriter.ReadRecord(root);
        var refits = record?.Options.Where(e => string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase))
                                    .Select(e => e.Name) ?? [];
        // The author's size switched on in its stead is as much ours: still worn, it is not the player's choice.
        if (g.Preference.AuthorSwitchedOn.TryGetValue(AutoRefitDecisions.GroupKey(dir, group), out string? authored))
            refits = refits.Append(authored);
        return AutoRefitDecisions.ChoseOtherwise(before, ticked, refits);
    }

    /// <summary>
    /// Whether this exact refit is already saved in the mod and still offered by the group — made from
    /// <paramref name="source"/>, where its entry records what it was made from: one read from another size before (a
    /// glove sized by its cloth, before it was sized by its top) is made again rather than put back on. An entry from
    /// before sources were recorded is put back, as it always was.
    /// </summary>
    /// <param name="source">The body mod folder and file the refit would be made from now; null compares no source.</param>
    /// <param name="layers">The other piece of its outfit it would be kept outside now (see
    /// <see cref="OutfitPartners.SameLayers"/>); null for none.</param>
    /// <param name="forced">Asked for with "Refit what I'm wearing now": a refit made before outfits were kept in
    /// order, or before a legs garment's chest went along, is made again rather than put back.</param>
    /// <param name="chestBeneath">The target chest a legs garment's waist is refitted along with now (see
    /// <see cref="SameChestBeneath"/>); null for none.</param>
    /// <param name="chestBeneathDir">The body <paramref name="chestBeneath"/> is of; null compares the file alone.</param>
    /// <param name="end">The hands or feet a glove or shoe rides on now, when not plainly matched on its own body (see
    /// <see cref="SameEnd"/>); null for plainly matched.</param>
    /// <param name="seam">The seam the garment would hold now (see <see cref="SameSeam"/>), and whether to compare it at
    /// all; null compares none.</param>
    internal static bool Existing(string root, string group, string option, string savePath,
                                  (string Dir, string Rel)? source = null,
                                  IReadOnlyDictionary<string, string>? layers = null, bool forced = false,
                                  string? chestBeneath = null, string? chestBeneathDir = null,
                                  (string Key, string Dir, string Rel)? end = null,
                                  (string? Key, bool Compare)? seam = null)
    {
        var record = BodyRetargetWriter.ReadRecord(root);
        if (record == null) return false;
        bool recorded = record.Options.Any(e => string.Equals(e.Name, option, StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(e.GamePath, savePath, StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase)
                                                && SameSource(e, source)
                                                && OutfitPartners.SameLayers(e.Layers, layers, forced)
                                                && SameChestBeneath(e, chestBeneath, forced, chestBeneathDir)
                                                && SameEnd(e, end)
                                                && SameSeam(e, seam, forced));
        return recorded && (PenumbraModMeta.TryReadFileOptions(root, group) ?? [])
                           .Any(o => string.Equals(o.Name, option, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether a refit held the seam it would hold now (see <see cref="RefitCore.SeamForGarment"/>). One recording none was
    /// made before the seam was held — or the rule did not apply to it — and is put back as it was unless the player asked
    /// for what they are wearing now; then it is the same only while the rule still does not apply (null and null), so a
    /// piece on another waist is never remade for it. A seam the fallback let go is the same seam.
    /// </summary>
    internal static bool SameSeam(BodyRetargetWriter.Entry e, (string? Key, bool Compare)? seam, bool forced)
    {
        if (seam is not { Compare: true } now) return true;
        if (e.Seam == null) return now.Key == null || !forced;
        return RefitCore.SameSeamKey(e.Seam, now.Key);
    }

    /// <summary>The record's entry for an option of a group at a game path, or null.</summary>
    internal static BodyRetargetWriter.Entry? RecordedEntry(string root, string group, string option, string savePath)
    {
        var record = BodyRetargetWriter.ReadRecord(root);
        return record?.Options.FirstOrDefault(e => string.Equals(e.Name, option, StringComparison.OrdinalIgnoreCase)
                                                   && string.Equals(e.GamePath, savePath, StringComparison.OrdinalIgnoreCase)
                                                   && string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The garment's side of a seam it shares with the other piece of its mod (see <see cref="RefitCore.ResolveSeamGate"/>),
    /// and the key its record compares; nulls when there is none (said in the log). The gate's answer is kept across runs
    /// (<see cref="RefitCore.CrossRunSeams"/>), keyed on the mod's files and the installed bodies. <c>Conclusive</c> is false
    /// when the answer could not be decided now — a candidate file locked, the chest's body not installed — and then the
    /// caller compares no seam with an existing refit.
    /// </summary>
    private (BodyRetarget.SharedSeam? Seam, string? Key, bool Conclusive) ResolveSharedSeam(
        string modRoot, Gathered g, BodyModIndex.State state, BodySizeCatalog vanillaCat, AutoRefitTargets targets,
        IReadOnlyList<PenumbraModMeta.Redirect> redirects, BodyRetargetWriter.Record? ownRecord, ModelParts garment,
        byte[] bytes, string race, string item)
    {
        void Note(string note) => log.Information("[Proteus] auto refit: {0}: {1}", item, note);
        if (RefitCore.SeamFilesOf(redirects, ownRecord, race, Note) is not { } files) return (null, null, true);
        // A mod with no split at all says so only at Debug: that is most outfit mods.
        void Said(RefitCore.SeamGate gate, string why)
        {
            if (gate.NoSplit) log.Debug("[Proteus] auto refit: {0}: shared seam: not held — {1}", item, why);
            else Note($"shared seam: not held — {why}");
        }
        string chestDir = targets.DirOf("_top"), legsDir = targets.DirOf("_dwn");
        if (state.Find(chestDir) is not { } chestEntry)
        {
            Note("shared seam: not held — the chest's body is not installed");
            return (null, null, false);
        }
        AssertOffFramework("reading the shared seam");
        string key = RefitCore.SeamCacheKey(modRoot, files, chestDir, legsDir, race,
                                            DetectionCache.BodiesOf(state.Version, EnabledBodies(g, state),
                                                                    VanillaPrint(vanillaCat, "_top", race)));
        var gate = RefitCore.CrossRunSeams.GetOrAdd(key, () => RefitCore.ResolveSeamGate(
            modRoot, files, race, chestDir, targets.Catalog("_top"), legsDir, targets.Catalog("_dwn"),
            (f, fileBytes, parts, bones) => ReadSource(g, state, chestEntry, vanillaCat, fileBytes, parts, bones, "_top",
                                                       race, false, f.File).Source,
            Note, chestName: chestEntry.Name));
        var (seam, seamKey, why) = RefitCore.SeamForGarment(gate, garment, bytes, chestDir, legsDir);
        if (seam == null) Said(gate, why);
        return (seam, seamKey, !gate.Transient);
    }

    /// <summary>
    /// Whether a legs garment's refit went along with <paramref name="chestBeneath"/> (see <see cref="TargetsOf"/>): only
    /// legs entries are asked, and only when a chest goes along now. One made onto another chest is made again — the
    /// belly differs between them, and a fork can name its chest's file as another body does; one recording none was
    /// made before the chest went along, and is put back as it was unless the player asked for what they are wearing now.
    /// </summary>
    private static bool SameChestBeneath(BodyRetargetWriter.Entry e, string? chestBeneath, bool forced, string? dir)
    {
        if (chestBeneath == null || !e.GamePath.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase)) return true;
        if (e.Targets == null || !e.Targets.TryGetValue(RefitCore.ChestBeneathKey, out string? recorded)) return !forced;
        return RefitCore.Normal(recorded) == RefitCore.Normal(chestBeneath)
               && (dir == null || string.Equals(e.BodyOf(RefitCore.ChestBeneathKey), dir, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether a glove's or shoe's refit rode on the hands or feet it would ride on now (see
    /// <see cref="RefitCore.EndKey"/>). A refit recording none was made on hands plainly matched on the arms' body — every
    /// refit before each part had its own body — and is the same only while they still are; one recording some is the
    /// same only on that very body and file. A change of the hands' size or body makes the glove again.
    /// </summary>
    private static bool SameEnd(BodyRetargetWriter.Entry e, (string Key, string Dir, string Rel)? end)
    {
        var recorded = e.Targets?.FirstOrDefault(t => t.Key.StartsWith("end:", StringComparison.Ordinal));
        if (recorded is not { Key: not null } had) return end == null;
        return end is { } now && now.Key == had.Key && RefitCore.Normal(now.Rel) == RefitCore.Normal(had.Value)
               && string.Equals(e.BodyOf(had.Key), now.Dir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether an entry was made from <paramref name="source"/>: by body mod folder and file where it records
    /// them, and taken as so where it does not.</summary>
    private static bool SameSource(BodyRetargetWriter.Entry e, (string Dir, string Rel)? source)
        => source is not { } s || e.SourceDir == null || e.SourceRel == null
           || (string.Equals(e.SourceDir, s.Dir, StringComparison.OrdinalIgnoreCase)
               && RefitCore.Normal(e.SourceRel) == RefitCore.Normal(s.Rel));

    /// <summary>
    /// Wear what was saved: Penumbra re-reads the mod, then the option is selected — in that order, or an option the
    /// save just added does not exist to it yet — and the character is redrawn.
    /// </summary>
    /// <param name="cutFrom">The option the refitted model came from: in a multi-choice group, the one it replaces.</param>
    /// <returns>Null when the refit is on; otherwise what Penumbra answered, for the player — a refit that was saved but
    /// could not be switched on must not be reported as worn.</returns>
    /// <param name="alsoOff">A remade refit's old option, taken off too in a multi-choice group (#122).</param>
    /// <param name="switchBackTo">A switch-back's ready selection (#122): ticked in place of <paramref name="cutFrom"/>
    /// (<see cref="RefitCore.SwitchBackSelection"/>), <paramref name="option"/> naming it for the log and the record.</param>
    private async Task<string?> Apply(Request r, string root, string group, string option, string? cutFrom,
                                      bool madeForGame, CancellationToken ct, bool authorSize = false,
                                      string? alsoOff = null, IReadOnlyList<string>? switchBackTo = null)
    {
        string dir = Path.GetFileName(root);
        bool multi = RefitCore.IsMulti(root, group);
        // The batch's own writes: what they set off waits for the batch's end (see CompositorService.ExpectOwnRefitWrite).
        lock (queueGate) batchSwitchedDirs.Add(dir);
        bool noneSet = false;
        await OnFramework(() =>
        {
            noneSet = NoneSlots(r).Count > 0;
            compositor.ExpectOwnModEdit(dir, "auto refit");
            compositor.ExpectOwnRefitWrite(dir);
            return penumbra.ReloadModDirectory(dir);
        });

        // A mod just made for the game's gear is still being registered; a setting written before it is, is lost.
        if (madeForGame)
        {
            var until = Environment.TickCount64 + MadeModTimeoutMs;
            while (await OnFramework(() => refitMods.IsPendingFor(dir)) && Environment.TickCount64 < until)
                await Task.Delay(250, ct);
        }

        // The mod as saved, for the guard below: read here, as it may wait for the file.
        var redirects = noneSet ? PenumbraModMeta.TryReadAllRedirects(root) : null;
        var answer = await OnFramework(() =>
        {
            // Picked in the Studio while this was saving: what was saved stays in the mod, and is not switched on.
            if (GivesWayToPick(dir, r.Forced, r.AskedAt)) throw new OperationCanceledException("picked in the Studio since");
            // Marked again in this framework step: the registration wait above may have outlived the first mark.
            compositor.ExpectOwnRefitWrite(dir);
            var settings = penumbra.GetModSettings(r.Collection, dir);
            if (madeForGame && settings is not { Enabled: true })
                penumbra.SetModEnabled(r.Collection, dir, true);

            // The collection's OWN setting, beneath any design hold, and the hold's — each switched from what it has
            // itself, and remembered apart (see AutoRefitPreference.HeldBefore). Every mod's settings are one call and
            // not a cheap one: read once, and read again beneath the temporary ones only when this mod is held.
            var effective = penumbra.GetCollectionModSettings(r.Collection, ignoreTemporary: false);
            var underneath = effective != null && effective.TryGetValue(dir, out var e) && e.Temporary
                ? penumbra.GetCollectionModSettings(r.Collection, ignoreTemporary: true)
                : effective;
            bool ownSetting = underneath != null && underneath.TryGetValue(dir, out var mine) && !mine.Inherited;
            var ticked = underneath != null && underneath.TryGetValue(dir, out mine)
                ? mine.Options.FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value
                : null;
            var held = designs.HeldSelection(r.Collection, dir, group, effective);

            List<string> Choose(IReadOnlyCollection<string>? from)
                => switchBackTo != null ? RefitCore.SwitchBackSelection(multi, from, switchBackTo, cutFrom)
                                        : RefitCore.SelectionFor(multi, option, from, cutFrom, alsoOff);
            // The last look, whatever led here: a worn piece set to None keeps its file. Judged on what is drawn, a
            // design's hold included. What was saved stays in the mod, not switched on.
            if (LookAtNone(r, dir, effective) is { } look)
            {
                var none = look.Against(redirects);
                if (LeftForNone(r, dir, group, option, none, none.Changed(group, Choose(none.Ticked(group)))))
                    throw new OperationCanceledException("it would change a piece set to None");
            }
            var selection = Choose(ticked);
            var ec = penumbra.SetModOption(r.Collection, dir, group, selection);
            log.Information("[Proteus] auto refit: selected {0} / {1} in {2}: {3}", group, string.Join(", ", selection),
                            dir, ec);
            if (ec is not (Penumbra.Api.Enums.PenumbraApiEc.Success or Penumbra.Api.Enums.PenumbraApiEc.NothingChanged))
                return ec.ToString();
            if (held != null)
                ChangeHold(r.Collection, dir, group, Choose(held), effective);

            // Remembered, so that the player picking something else in this group later is taken as their choice.
            // An author's size switched on is remembered by name, so that it too reads as ours (see ChoseOtherwise).
            if (config.AutoRefitByCollection.TryGetValue(r.Collection.ToString("D"), out var pref))
            {
                string key = AutoRefitDecisions.GroupKey(dir, group);
                // Whether the collection had a setting of its own for the mod, judged when Proteus switches the FIRST
                // group of it: by the second, the setting the first switch made would read as the player's.
                if (!ownSetting && !pref.SwitchedOn.Any(k => k.StartsWith(dir + "|", StringComparison.OrdinalIgnoreCase)))
                    pref.InheritedBefore.Add(dir);
                // What was ticked before the FIRST switch, for undo: a later switch would only record a refit.
                if (!pref.SwitchedOn.Contains(key) && !pref.Before.ContainsKey(key))
                {
                    pref.Before[key] = ticked?.ToList() ?? [];
                    if (held != null) pref.HeldBefore[key] = [.. held];
                }
                bool changed = pref.SwitchedOn.Add(key);
                if (authorSize)
                {
                    changed |= !pref.AuthorSwitchedOn.TryGetValue(key, out string? had) || had != option;
                    pref.AuthorSwitchedOn[key] = option;
                }
                else changed |= pref.AuthorSwitchedOn.Remove(key);
                if (changed) config.Save();
            }

            // The walk after this redraw sees the refit worn and must leave it be.
            long quiet = Environment.TickCount64 + OwnChangeQuietMs;
            string piece = r.Slot + "|" + r.Worn.GamePath;
            ours[piece] = quiet;
            lock (queueGate) batchOurs.Add(piece);
            // Held for the one redraw at the batch's end while the batch runs.
            compositor.RedrawForChangedModel($"auto refit: {r.Slot} switched on", deferWhileHeld: true);
            return (string?)null;
        });
        return answer;
    }

    internal static IReadOnlyDictionary<string, List<string>>? OptionsOf(
        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? settings, string dir)
        => settings != null && settings.TryGetValue(dir, out var s) ? s.Options : null;

    /// <summary>What chat calls the piece: the game's name for the game's gear, the mod and the part for a mod's.</summary>
    private static string ItemName(Request r, Gathered g)
    {
        if (g.Vanilla is { } pick) return pick.ItemName;
        string dir = r.Worn.ModDir ?? "";
        string mod = g.Mods.TryGetValue(dir, out string? name) && name.Length > 0 ? name : dir;
        return string.Format(Strings.AutoRefit.ItemInModFmt, mod, SlotName(r.Slot));
    }

    internal static string SlotName(string slot) => slot switch
    {
        "_top" => Strings.Parts.RetargetChest,
        "_dwn" => Strings.Parts.RetargetLegs,
        "_glv" => Strings.Parts.RetargetHands,
        "_sho" => Strings.Parts.RetargetFeet,
        "_nek" => Strings.Common.SlotNecklace,
        "_ear" => Strings.Common.SlotEarrings,
        "_wrs" => Strings.Common.SlotBracelets,
        "_rir" => Strings.Common.SlotRightRing,
        "_ril" => Strings.Common.SlotLeftRing,
        _ => slot,
    };

    // ── telling the player ──────────────────────────────────────────────────

    // Chat is for what the player has to know: a refit finished (one line for the whole batch), a refit failed (once per
    // piece a session), the chosen body is missing (once per collection). Everything else — a piece left alone because
    // it already fits, could not be read or has no size here — goes to the status line under the setting and to the
    // log. Players reported the chat log flooding: a refit said it was starting and that it was done, per slot, and a
    // piece with no body skin said so on every equip.

    /// <summary>
    /// Under a remake (#122), a garment that needs no refit for the chosen body switches its group back from the old
    /// refit to the author's selection (<see cref="AutoRefitDecisions.SwitchBacks"/>) — the old refit is never left on.
    /// Each group through <see cref="Apply"/> with a ready selection, as the author's size. Returns false when there is no
    /// remake (the caller does what it always did); true when the switch-back ran, failed or not.
    /// </summary>
    /// <param name="authorSize">The author's size for the body, when known: (its group, option, the option worn there).</param>
    /// <param name="file">The file drawn once switched back; null for the author's file the piece is worn from.</param>
    private async Task<bool> SwitchBackToSource(Request r, string item, string body, string why, CancellationToken ct,
                                                (string Group, string Option, string? WornOption)? authorSize = null,
                                                string? file = null)
    {
        if (r.Remake is not { } remake || r.ModRoot is not { } root) return false;
        // Only while the old refit is still ticked: a path with no reread (an accessory) must never switch back over a
        // pick the player made since the walk (#122).
        string dir = Path.GetFileName(root);
        bool stillTicked = await OnFramework(() =>
            penumbra.GetModSettings(r.Collection, dir) is { } ms
            && ms.Options.FirstOrDefault(o => string.Equals(o.Key, remake.Group, StringComparison.OrdinalIgnoreCase)).Value is { } on
            && on.Contains(remake.OwnOption, StringComparer.OrdinalIgnoreCase));
        if (!stillTicked)
        {
            log.Information("[Proteus] auto refit: {0}: {1} is no longer ticked in {2}; left as chosen", item, remake.OwnOption,
                            remake.Group);
            Outcome(r, onTarget: false, null);
            return true;
        }
        // Every group before the first is switched: all of them, or none.
        if (await NoneGuardFor(r, root) is { } none
            && LeftForNone(r, dir, remake.Group, authorSize?.Option ?? string.Join(", ", remake.BackTo), none,
                           SwitchBackWouldChange(none, root, remake, authorSize)))
            return true;
        foreach (var sb in AutoRefitDecisions.SwitchBacks(remake, authorSize))
        {
            if (sb.Options.Count == 0) continue;
            if (await Apply(r, root, sb.Group, sb.Options[0], sb.CutFrom, madeForGame: false, ct, authorSize: true,
                            switchBackTo: sb.Options) is { } failed)
            {
                Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"),
                                      item, failed));
                return true;
            }
            log.Information("[Proteus] auto refit: {0}: {1} switched back to the author's {2} in {3}: {4}", item,
                            remake.OwnOption, string.Join(", ", sb.Options), sb.Group, why);
        }
        Outcome(r, onTarget: true, null, file ?? r.Worn.Rel);
        if (body.Length > 0) Finished(item, body);   // no "Refitted to :" line when no body is known (jewellery)
        return true;
    }

    /// <summary>A refit failed: shown under the setting, and in chat the first time this piece fails this session.</summary>
    private void Fail(Request r, string message)
    {
        Outcome(r, onTarget: false, null);
        Say(message, problem: true);
        if (toldFailed.TryAdd(r.Worn.Key, 0)) Chat(message, problem: true);
    }

    /// <summary>Show under the setting, and in the log. Not chat — see above.</summary>
    private void Say(string message, bool problem = false)
    {
        current = current with { Message = message, Failed = problem };
        log.Information("[Proteus] auto refit: {0}", message);
    }

    /// <summary>A piece now wears its refit; said with the rest of the batch when the queue runs dry.</summary>
    private void Finished(string item, string body)
    {
        lock (queueGate) finished.Add((item, body));
    }

    /// <summary>Say, in one chat line, everything refitted since the last time. Called under <see cref="queueGate"/>.</summary>
    private void FlushSummary()
    {
        if (finished.Count == 0) return;
        string fmt = ProteusLoc.Localize("Chat.AutoRefit.Summary.Fmt", "[Proteus] Refitted to {0}: {1}.");
        var byBody = finished.GroupBy(f => f.Body, StringComparer.Ordinal)
                             .Select(g => string.Format(fmt, g.Key, string.Join(", ", g.Select(f => f.Item).Distinct())));
        finished.Clear();
        Chat(string.Join(" ", byBody), problem: false);
    }

    /// <summary>
    /// Print to chat. Onto the framework thread, with the catch INSIDE the lambda, since the returned task (which would
    /// capture the exception) is discarded.
    /// </summary>
    private void Chat(string message, bool problem)
    {
        if (disposed) return;
        try
        {
            _ = Plugin.Framework.RunOnFrameworkThread(() =>
            {
                try
                {
                    if (disposed) return;
                    Plugin.ChatGui.Print(new SeStringBuilder().AddUiForeground(message, problem ? (ushort)17 : (ushort)45)
                                                              .Build());
                }
                catch (Exception ex)
                {
                    log.Warning(ex, "[Proteus] auto refit: could not print to chat");
                }
            });
        }
        catch (Exception ex)
        {
            // Thrown before the hop, by a framework being torn down: from inside RunQueue's catch it would escape the
            // runner, faulting a task nobody observes.
            log.Warning(ex, "[Proteus] auto refit: could not reach the framework to print to chat");
        }
    }
}
