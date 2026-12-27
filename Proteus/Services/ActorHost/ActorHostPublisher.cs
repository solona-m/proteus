using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Proteus.Interop;

namespace Proteus.Services.ActorHost;

/// <summary>
/// B3 publisher: takes a composed actor look and publishes it through a private temporary Penumbra collection using the
/// M2-safe carrier (freeze current resolved resources + shell temp mod + redraw only this actor). No persistent settings,
/// no files outside the actor output/temp root. Rollback removes only our tags/collection and never assumes the actor
/// still occupies the same table index. The output directory is kept for diagnosis after rollback (it is not referenced
/// once the temporary collection is gone).
/// </summary>
public sealed class ActorHostPublisher : IActorHostPublisher, IDisposable
{
    private const string Identity = "Proteus.ActorHost";
    private const int FreezePriority = 0;
    private const int ShellPriority = 100;
    private const string FreezeTagPrefix = "ProteusActorHost freeze";
    private const string ShellTagPrefix = "ProteusActorHost shell";
    private static readonly Regex EquipmentMaterialRe = new(
        @"^chara/equipment/e(\d{4})/material/(v\d{4})/([^/]+\.mtrl)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IObjectTable objects;
    private readonly PenumbraBridge penumbra;
    private readonly ActorHostPreflight preflight;
    private readonly ActorHostComposer composer;
    private readonly IPluginLog log;
    private readonly GlamourerBridge glamourer;
    private readonly GearBindingService gearBindings;
    private readonly object gate = new();
    // One independent publish per actor. Each receipt owns its own temp collection, freeze/shell temp mods and output root;
    // actors in different original collections (or even the same one) may be active at once.
    private readonly Dictionary<int, ActorHostPublishReceipt> active = new();
    // Auto-refresh: for each actor we track the bound mods' settings in its ORIGINAL collection. A change (e.g. the user
    // picks another Bodysuit option in Penumbra) triggers a safe rebuild: roll the temp collection back, let the actor
    // return to its original collection, then capture/plan/compose/publish again. Watches survive a rebuild that yields
    // no overlay (e.g. -Omit-), so selecting an option again can republish automatically.
    private sealed record WatchEntry(Guid OriginalCollection, nint GameObjectAddress, IReadOnlyList<string> BoundMods, string Fingerprint, string GearFingerprint);
    private sealed record PendingRefresh(Guid OriginalCollection, nint GameObjectAddress, long DueAt, int Attempts);
    private readonly Dictionary<int, WatchEntry> watches = new();
    private readonly Dictionary<int, PendingRefresh> pending = new();
    // Deferred settle redraws after a rollback: Penumbra resource reloads triggered by removing the temp mods/collection
    // can land after the immediate RedrawObject; a follow-up redraw ~0.9s later clears stale shell/shadow residue.
    private readonly Dictionary<int, (nint Address, long DueAt, string Reason)> deferredRedraws = new();
    // M6 stutter work: the expensive Compose runs on a worker; capture/plan and validate/publish stay on the main thread.
    // Only one background compose is allowed at a time (see AutoManager/AutoRefreshTick); loading entries count as tracked.
    private sealed record LoadOutcome(ActorHostComposeResult? Result, Exception? Error, long ComposeMs);
    private sealed class LoadingEntry
    {
        public int ActorIndex;
        public ActorHostContext Context = null!;
        public ActorHostPlan Plan = null!;
        public string OutputRoot = "";
        public string SettingsFingerprint = "";
        public string? MetaBlob;
        public string ResourceFingerprint = "";
        public bool FromAutoRefresh;
        public Task<LoadOutcome> Task = null!;
        public volatile bool Canceled;
    }
    private readonly Dictionary<int, LoadingEntry> loading = new();
    private int cancelingLoads;   // canceled background composes still writing; counted as tracked until their task ends
    private long nextAutoRefreshTick;
    private volatile bool localTakeoverActive;
    private volatile ActorHostLocalResult? lastLocalResult;

    public ActorHostPublisher(IObjectTable objects, PenumbraBridge penumbra, ActorHostPreflight preflight,
                              ActorHostComposer composer, IPluginLog log, GlamourerBridge glamourer,
                              GearBindingService gearBindings)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.preflight = preflight;
        this.composer = composer;
        this.log = log;
        this.glamourer = glamourer;
        this.gearBindings = gearBindings;
    }

    public bool IsActive { get { lock (gate) return active.Count > 0; } }

    /// <summary>True while this actor has an active shell, a pending rebuild or a watch-only session.</summary>
    public bool IsTracked(int actorIndex) { lock (gate) return active.ContainsKey(actorIndex) || watches.ContainsKey(actorIndex) || pending.ContainsKey(actorIndex) || loading.ContainsKey(actorIndex); }

    /// <summary>True while this actor currently has a published shell (not merely a watch-only session).</summary>
    public bool IsActorActive(int actorIndex) { lock (gate) return active.ContainsKey(actorIndex); }

    /// <summary>Distinct actors currently tracked (active + watch + pending), used by the auto-manager's session cap.</summary>
    public int TrackedCount { get { lock (gate) return active.Keys.Concat(watches.Keys).Concat(pending.Keys).Concat(loading.Keys).Distinct().Count() + Volatile.Read(ref cancelingLoads); } }

    /// <summary>Number of background compose jobs currently in flight (at most one is started at a time by the auto paths).</summary>
    public int LoadingCount { get { lock (gate) return loading.Count + Volatile.Read(ref cancelingLoads); } }

    /// <summary>M6/P2: true only while the auto-manager has successfully suppressed the old local second-skin pipeline.
    /// While true, index 0 and actors in the player's current collection may be published by actor-host; while false the
    /// M5 exclusions apply (fail-closed if suppression is not ready).</summary>
    public bool LocalTakeoverActive => localTakeoverActive;

    public void SetLocalTakeoverActive(bool active) => localTakeoverActive = active;

    /// <summary>The local player's last actor-host compose/publish outcome, for the original status footer while
    /// unified actor-host owns local composition. Null until actor #0 has completed an attempt in this load.</summary>
    public ActorHostLocalResult? LastLocalResult => lastLocalResult;

    private void NoteLocalResult(ActorHostContext ctx, bool success, int redirects, int files, string? error)
    {
        if (ctx.Identity.ObjectIndex != 0) return;
        lastLocalResult = new ActorHostLocalResult(0, ctx.Identity.Name, success, redirects, files, error, DateTime.UtcNow);
    }

    public List<string> Status()
    {
        lock (gate)
        {
            var lines = new List<string>();
            foreach (var r in active.Values.OrderBy(r => r.Identity.ObjectIndex))
                lines.Add($"actorpublish: ON actor=#{r.Identity.ObjectIndex} {r.Identity.Name}; tempCollection={r.TemporaryCollection:D}; "
                        + $"tags=[{string.Join(", ", r.TempMods.Select(t => $"{t.Tag}@{t.Priority}"))}]; outputs={r.OutputFiles.Count}");
            foreach (var idx in pending.Keys.OrderBy(x => x))
                lines.Add($"actorpublish: auto-refresh #{idx} pending rebuild (waiting for the original collection to settle)");
            foreach (var idx in loading.Keys.OrderBy(x => x))
                lines.Add($"actorpublish: actor #{idx} loading (background compose; publish pending)");
            foreach (var idx in watches.Keys.Where(x => !active.ContainsKey(x) && !pending.ContainsKey(x)).OrderBy(x => x))
                lines.Add($"actorpublish: auto-refresh watch #{idx} (shell off; waiting for an enabled overlay in its original collection)");
            if (lines.Count == 0) return ["actorpublish: off (no active publish)"];
            lines.Add("actorpublish: run '/proteus actorpublish off' to clean up all actor publishes, or '/proteus actorpublish off <index>' for one");
            return lines;
        }
    }

    /// <summary>Full B3 run: capture #index, plan, compose to an isolated temp output root, validate and publish.
    /// No state changes when capture/plan/compose/validation fails.</summary>
    public List<string> Begin(int actorIndex)
    {
        lock (gate)
        {
            if (active.ContainsKey(actorIndex))
                return [$"actorpublish: actor #{actorIndex} already active; run '/proteus actorpublish off {actorIndex}' first", .. Status()];
            if (pending.ContainsKey(actorIndex))
                return [$"actorpublish: actor #{actorIndex} has an auto-refresh pending; wait a moment or run '/proteus actorpublish off {actorIndex}' first"];
            if (actorIndex < 0)
                return [$"actorpublish: invalid object index {actorIndex}"];
            if (actorIndex == 0 && !localTakeoverActive)
                return ["actorpublish: refusing local player index 0; enable the unified '全场景角色绑定优化' switch first so the old local second-skin is suppressed"];
            var context = preflight.Capture(actorIndex, out var captureError);
            if (context == null) return [$"actorpublish: capture refused: {captureError}"];
            if (!context.DrawCollectionVerified || context.DrawCollectionId != context.CollectionId)
                return [$"actorpublish: #{actorIndex} already draws with {context.DrawCollectionName}({context.DrawCollectionId:D}) "
                      + "instead of its original collection; refusing to replace an existing temp/different assignment"];
            if (IsBlockedByPlayerCollection(context.CollectionId))
                return ["actorpublish: the actor's original collection is the local player's current collection "
                      + "(or cannot be verified); refusing to avoid the old local second-skin conflict"];
            var evidence = ActorHostPreflight.EvidenceProblems(context);
            if (evidence.Count > 0)
                return ["actorpublish: B1 evidence gate refused; nothing changed", .. evidence];

            var plan = preflight.BuildPlannedPlan(context, out _, out _, out var planError);
            if (plan == null || !plan.Go)
                return [$"actorpublish: plan not Go: {planError ?? string.Join(" | ", plan?.Blockers ?? ["no plan"])}"];

            var outputRoot = Path.Combine(Path.GetTempPath(), "ProteusActorScope", "out",
                $"actor-{actorIndex}-{DateTime.Now:yyyyMMdd-HHmmss}");
            ActorHostComposeResult composition;
            try { composition = composer.Compose(context, plan, outputRoot); }
            catch (Exception ex)
            {
                log.Error(ex, "[Proteus] actorpublish compose failed");
                TryDeleteDirectory(outputRoot);
                return [$"actorpublish: compose failed: {ex.GetType().Name}: {ex.Message} (see log)"];
            }

            var request = new ActorHostPublishRequest { Context = context, Plan = plan, Composition = composition };
            var problems = Validate(request);
            if (problems.Count > 0)
            {
                TryDeleteDirectory(outputRoot);
                return ["actorpublish: validation refused; nothing published", .. problems];
            }

            var receipt = PublishCore(request, out var publishLines);
            return publishLines;
        }
    }

    /// <summary>
    /// M6 stutter work (auto paths only): do the main-thread capture/plan, then run the expensive Compose on a worker and
    /// return immediately. The next AutoRefreshTick publishes it when the worker finishes, after re-checking that the
    /// actor's collection/gear/settings did not change during the compose. Manual /proteus actorpublish on still uses the
    /// synchronous <see cref="Begin"/>.
    /// </summary>
    public bool QueueBegin(int actorIndex)
    {
        lock (gate)
        {
            if (active.ContainsKey(actorIndex) || pending.ContainsKey(actorIndex) || loading.ContainsKey(actorIndex)) return false;
            if (actorIndex < 0) return false;
            if (actorIndex == 0 && !localTakeoverActive) return false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var context = preflight.Capture(actorIndex, out _);
            if (context == null) return false;
            if (!context.DrawCollectionVerified || context.DrawCollectionId != context.CollectionId) return false;
            if (IsBlockedByPlayerCollection(context.CollectionId)) return false;
            if (ActorHostPreflight.EvidenceProblems(context).Count > 0) return false;
            var plan = preflight.BuildPlannedPlan(context, out _, out _, out _);
            if (plan == null || !plan.Go) return false;
            if (penumbra.GetMetaManipulations(actorIndex) is null) return false;
            StartLoadLocked(actorIndex, context, plan, fromAutoRefresh: false, NewLoadOutputRoot(actorIndex));
            log.Information("[Proteus] actorpublish: queued background compose for actor #{0} (capture+plan {1}ms)", actorIndex, sw.ElapsedMilliseconds);
            return true;
        }
    }

    private string NewLoadOutputRoot(int actorIndex)
        => Path.Combine(Path.GetTempPath(), "ProteusActorScope", "out", $"actor-{actorIndex}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");

    private void StartLoadLocked(int actorIndex, ActorHostContext context, ActorHostPlan plan, bool fromAutoRefresh, string outputRoot)
    {
        var entry = new LoadingEntry
        {
            ActorIndex = actorIndex,
            Context = context,
            Plan = plan,
            OutputRoot = outputRoot,
            FromAutoRefresh = fromAutoRefresh,
            SettingsFingerprint = BuildFingerprint(context.CollectionId, context.BoundModDirectories),
            MetaBlob = penumbra.GetMetaManipulations(actorIndex),
            ResourceFingerprint = ResourceFingerprint(context),
        };
        entry.Task = Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var result = composer.Compose(context, plan, outputRoot);
                return new LoadOutcome(result, null, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                return new LoadOutcome(null, ex, sw.ElapsedMilliseconds);
            }
        });
        loading[actorIndex] = entry;
    }

    private void CancelLoadLocked(int actorIndex, List<string> lines)
    {
        if (!loading.TryGetValue(actorIndex, out var entry)) return;
        entry.Canceled = true;
        loading.Remove(actorIndex);
        Interlocked.Increment(ref cancelingLoads);
        _ = entry.Task.ContinueWith(t =>
        {
            try { TryDeleteDirectory(entry.OutputRoot); }
            catch { /* temp cleanup only */ }
            finally { Interlocked.Decrement(ref cancelingLoads); }
        }, TaskScheduler.Default);
        lines.Add($"actorpublish: canceled in-flight background load for actor #{actorIndex} (output discarded)");
    }

    /// <summary>Clean up one actor's publish/auto-refresh when <paramref name="actorIndex"/> is given, otherwise every
    /// active actor publish and watch. Each receipt is independent: one failed deletion stays retryable while the others
    /// still clean up.</summary>
    public List<string> End(int? actorIndex = null)
    {
        lock (gate)
        {
            var indices = new HashSet<int>();
            if (actorIndex is { } one)
            {
                indices.Add(one);
            }
            else
            {
                foreach (var k in active.Keys) indices.Add(k);
                foreach (var k in watches.Keys) indices.Add(k);
                foreach (var k in pending.Keys) indices.Add(k);
                foreach (var k in loading.Keys) indices.Add(k);
            }
            if (indices.Count == 0) return ["actorpublish: off (no active publish)"];

            var lines = new List<string>();
            var cleanedAny = false;
            foreach (var idx in indices.OrderBy(x => x))
            {
                if (loading.ContainsKey(idx))
                {
                    CancelLoadLocked(idx, lines);
                    cleanedAny = true;
                    if (!active.ContainsKey(idx) && !watches.ContainsKey(idx) && !pending.ContainsKey(idx)) continue;
                }
                if (active.TryGetValue(idx, out var receipt))
                {
                    cleanedAny = true;
                    lines.Add($"actorpublish: cleaning up actor #{idx} ({receipt.Identity.Name})...");
                    var tempGone = RollbackCore(receipt, redraw: true, lines);
                    if (tempGone)
                    {
                        active.Remove(idx);
                        watches.Remove(idx);
                        pending.Remove(idx);
                        lines.Add($"actorpublish: OFF — actor #{idx} returned to its original collection; "
                                + "temp mods/collection removed. Output files kept for diagnosis at " + receipt.OutputRoot);
                    }
                    else
                    {
                        lines.Add($"actorpublish: WARNING — temporary collection deletion was not confirmed for actor #{idx}; "
                                + $"keeping that session — retry '/proteus actorpublish off {idx}'");
                        continue;
                    }
                }
                if (!active.ContainsKey(idx))
                {
                    var hadWatch = watches.Remove(idx);
                    var hadPending = pending.Remove(idx);
                    if (hadWatch || hadPending)
                    {
                        cleanedAny = true;
                        lines.Add($"actorpublish: auto-refresh watch stopped for actor #{idx}");
                    }
                }
            }
            if (!cleanedAny)
                return [actorIndex is { } missing
                    ? $"actorpublish: off (actor #{missing} has no active publish or auto-refresh watch)"
                    : "actorpublish: off (no active publish)"];
            return lines;
        }
    }

    public IReadOnlyList<string> Validate(ActorHostPublishRequest request)
    {
        var idx = request.Context.Identity.ObjectIndex;
        bool valid = false;
        nint address = 0;
        if (idx >= 0 && idx < objects.Length && objects[idx] is ICharacter current)
        {
            valid = current.IsValid();
            address = current.Address;
        }
        return ValidationProblems(request, objects.Length, valid, address, localTakeoverActive);
    }

    /// <summary>Pure validation gate; the live overload only reads the actor-table slot to fill the last three args.</summary>
    internal static List<string> ValidationProblems(ActorHostPublishRequest request, int currentLength,
        bool currentValid, nint currentAddress, bool allowLocalPlayer = false)
    {
        var errors = new List<string>();
        var ctx = request.Context;
        var c = request.Composition;
        if (!request.Plan.Go) errors.Add("plan is not Go");
        if (ctx.Identity.ObjectIndex < 0)
            errors.Add("invalid object index");
        else if (ctx.Identity.ObjectIndex == 0 && !allowLocalPlayer)
            errors.Add("refusing local player index; this slice publishes a non-local actor only");
        else if (ctx.Identity.ObjectIndex >= currentLength || !currentValid
              || currentAddress != ctx.Identity.GameObjectAddress)
            errors.Add("actor is no longer valid at the captured object index/address");
        errors.AddRange(ActorHostPreflight.EvidenceProblems(ctx));
        if (string.IsNullOrWhiteSpace(c.OutputRoot) || !Path.IsPathRooted(c.OutputRoot))
            errors.Add("composition output root is not absolute");
        var outputRootFull = string.IsNullOrWhiteSpace(c.OutputRoot) || !Path.IsPathRooted(c.OutputRoot)
            ? string.Empty
            : Path.GetFullPath(c.OutputRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var tempRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ProteusActorScope", "out"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (outputRootFull.Length > 0
            && !(string.Equals(outputRootFull, tempRoot, StringComparison.OrdinalIgnoreCase)
                 || outputRootFull.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            errors.Add($"output root is not under the actor temp root: {outputRootFull}");
        if (c.Redirects.Count == 0) errors.Add("composition produced no redirects");
        if (c.Manipulations.Count > 0)
            errors.Add($"composition needs {c.Manipulations.Count} manipulation(s) and this slice has no encoder");
        if (c.Files.Count == 0) errors.Add("composition produced no files");
        if (c.Warnings.Any(w => w.StartsWith("ShellWriteFailures=", StringComparison.OrdinalIgnoreCase)))
            errors.Add("composition reported ShellWriteFailures; refusing to publish a partial shell");
        if (c.Warnings.Any(w => w.StartsWith("SkinWriteFailures=", StringComparison.OrdinalIgnoreCase)))
            errors.Add("composition reported SkinWriteFailures; refusing to publish partial skin output");
        foreach (var (gamePath, file) in c.Redirects)
        {
            if (string.IsNullOrWhiteSpace(gamePath)) errors.Add("empty game path in redirects");
            if (!Path.IsPathRooted(file) || !File.Exists(file))
                errors.Add($"redirect target missing: {gamePath} -> {file}");
            else if (outputRootFull.Length > 0)
            {
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(outputRootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"redirect target is outside the actor output root: {gamePath} -> {full}");
            }
        }
        return errors;
    }

    /// <summary>Publish an already composed/validated request; used by Begin and available to tests as the contract entry.</summary>
    public ActorHostPublishReceipt? Publish(ActorHostPublishRequest request)
    {
        lock (gate)
        {
            if (active.ContainsKey(request.Context.Identity.ObjectIndex)) return null;
            return PublishCore(request, out _);
        }
    }

    private ActorHostPublishReceipt? PublishCore(ActorHostPublishRequest request, out List<string> lines)
    {
        lines = [];
        var problems = Validate(request);
        if (problems.Count > 0)
        {
            lines.AddRange(["actorpublish: refused before any state change", .. problems]);
            NoteLocalResult(request.Context, false, 0, 0, string.Join(" | ", problems));
            return null;
        }
        var ctx = request.Context;
        var composition = request.Composition;
        // Read the actor's original meta manipulations BEFORE assigning the temporary collection: IMC/EQP/AttributeMask
        // edits from its original collection must be carried into the freeze temp mod, or non-hosted gear (e.g. shoes whose
        // IMC redirects the material folder) loses its variant/visibility after the collection switch.
        var originalMeta = penumbra.GetMetaManipulations(ctx.Identity.ObjectIndex);
        if (originalMeta == null)
        {
            lines.Add("actorpublish: original meta manipulations unavailable; refusing before any state change");
            NoteLocalResult(ctx, false, 0, 0, "original meta manipulations unavailable");
            return null;
        }
        lines.Add($"actorpublish: original meta manipulations: {(originalMeta == null ? "unavailable" : $"{originalMeta.Length} chars")}");
        // Penumbra has no hide/alias API for temporary collections; only the creation name is visible. Name the temporary
        // collection exactly like the actor's original collection so the per-actor collection name in Penumbra stays the
        // actor's bound collection (Default / ActorTest / YAB). While active Penumbra may list same-named temporary
        // entries (one per active actor, without the original's settings); rollback/off deletes them and the original is
        // untouched. If the original name is unavailable, fall back to a clearly marked temporary name.
        var tempName = string.IsNullOrWhiteSpace(ctx.CollectionName)
            ? $"Proteus 全场景优化（临时） #{ctx.Identity.ObjectIndex}"
            : ctx.CollectionName;
        var (createEc, tempId) = penumbra.CreateTemporaryCollection(Identity, tempName);
        if (createEc != PenumbraApiEc.Success || tempId == Guid.Empty)
        {
            lines.Add($"actorpublish: CreateTemporaryCollection -> {createEc}; nothing changed");
            NoteLocalResult(ctx, false, 0, 0, $"CreateTemporaryCollection -> {createEc}");
            return null;
        }
        var freezes = BuildFreezePaths(ctx.Resources, composition.Redirects.Keys);
        // Losing the original collection also loses any Penumbra IMC manipulation that redirected a gear slot's vanilla
        // material folder (e.g. v0032) to the folder its mod supplies (e.g. v0001). Freeze the vanilla-folder aliases to
        // the files the original collection actually resolved, so non-hosted gear (shoes) stays visible.
        var aliases = BuildVariantAliases(ctx,
            (modelPath, variant) => ImcEntrySource.FromGame(ReadRawGameFile, modelPath, variant));
        var aliasesAdded = 0;
        foreach (var (gamePath, actual) in aliases)
            if (freezes.TryAdd(gamePath, actual)) aliasesAdded++;
        lines.Add($"actorpublish: variant aliases={aliasesAdded} (e.g. {string.Join("; ", aliases.Keys.Take(6))})");
        var temps = new List<ActorHostTempTag>
        {
            new($"{FreezeTagPrefix} #{ctx.Identity.ObjectIndex}", FreezePriority),
            new($"{ShellTagPrefix} #{ctx.Identity.ObjectIndex}", ShellPriority),
        };
        var receipt = new ActorHostPublishReceipt(ctx.Identity, ctx.CollectionId, ctx.DrawCollectionId, tempId,
            temps, composition.OutputRoot, composition.Files);
        lines.Add($"actorpublish: actor=#{ctx.Identity.ObjectIndex} {ctx.Identity.Name}; originalCollection={ctx.CollectionName}({ctx.CollectionId:D}); "
                + $"tempCollection={tempId:D}; shellRedirects={composition.Redirects.Count}; files={composition.Files.Count}; "
                + $"manipulations={composition.Manipulations.Count}; freezeResources={freezes.Count}");

        var assignEc = penumbra.AssignTemporaryCollection(tempId, ctx.Identity.ObjectIndex, forceAssignment: true);
        if (assignEc != PenumbraApiEc.Success)
        {
            var del = penumbra.DeleteTemporaryCollection(tempId);
            lines.Add($"actorpublish: AssignTemporaryCollection -> {assignEc}; cleanup delete -> {del}; nothing published");
            NoteLocalResult(ctx, false, composition.Redirects.Count, composition.Files.Count,
                $"AssignTemporaryCollection -> {assignEc}");
            return null;
        }
        // From here on keep active so a failed cleanup can be retried via '/proteus actorpublish off'.
        active[ctx.Identity.ObjectIndex] = receipt;

        if ((freezes.Count > 0 || originalMeta!.Length > 0)
            && !penumbra.SetTemporaryMod(receipt.TempMods[0].Tag, tempId, freezes, FreezePriority,
                manipString: originalMeta!))
        {
            lines.Add("actorpublish: freeze temp mod was refused");
            if (RollbackCore(receipt, redraw: true, lines)) DropActiveAndPending(ctx.Identity.ObjectIndex);
            NoteLocalResult(ctx, false, composition.Redirects.Count, composition.Files.Count, "freeze temp mod was refused");
            return null;
        }

        var shellPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in composition.Redirects) shellPaths[gamePath] = file;
        if (!penumbra.SetTemporaryMod(receipt.TempMods[1].Tag, tempId, shellPaths, ShellPriority))
        {
            lines.Add("actorpublish: shell temp mod was refused");
            if (RollbackCore(receipt, redraw: true, lines)) DropActiveAndPending(ctx.Identity.ObjectIndex);
            NoteLocalResult(ctx, false, composition.Redirects.Count, composition.Files.Count, "shell temp mod was refused");
            return null;
        }

        var redrawn = penumbra.RedrawObject(ctx.Identity.ObjectIndex);
        lines.Add($"actorpublish: shell temp mod ON ({composition.Redirects.Count} redirects, priority {ShellPriority}); redrawn={redrawn}");
        if (!redrawn)
        {
            lines.Add("actorpublish: RedrawObject returned false; rolling back");
            if (RollbackCore(receipt, redraw: false, lines)) DropActiveAndPending(ctx.Identity.ObjectIndex);
            NoteLocalResult(ctx, false, composition.Redirects.Count, composition.Files.Count, "RedrawObject returned false");
            return null;
        }
        lines.Add("actorpublish: expected real Cosmic Bodysuit on this actor only; run '/proteus actorpublish off' to restore");
        watches[ctx.Identity.ObjectIndex] = NewWatch(ctx);
        pending.Remove(ctx.Identity.ObjectIndex);
        NoteLocalResult(ctx, true, composition.Redirects.Count, composition.Files.Count, null);
        return receipt;
    }

    public IReadOnlyList<string> Rollback(ActorHostPublishReceipt receipt)
    {
        lock (gate)
        {
            var lines = new List<string>();
            var gone = RollbackCore(receipt, redraw: true, lines);
            if (gone && active.TryGetValue(receipt.Identity.ObjectIndex, out var current) && ReferenceEquals(current, receipt))
                Forget(receipt.Identity.ObjectIndex);
            return lines;
        }
    }

    private void Forget(int actorIndex)
    {
        active.Remove(actorIndex);
        watches.Remove(actorIndex);
        pending.Remove(actorIndex);
    }

    /// <summary>After a failed publish that successfully rolled its temp collection back, forget the active/pending
    /// session but KEEP its watch: the actor is back on its original collection, so a later settings change (or manual
    /// action) can rebuild it automatically.</summary>
    private void DropActiveAndPending(int actorIndex)
    {
        active.Remove(actorIndex);
        pending.Remove(actorIndex);
    }

    private bool RollbackCore(ActorHostPublishReceipt receipt, bool redraw, List<string> lines)
    {
        bool shellRemoved = false;
        bool tempDeleted = false;
        try
        {
            if (receipt.TempMods.LastOrDefault(t => t.Priority == ShellPriority) is { } shell)
            {
                shellRemoved = penumbra.RemoveTemporaryMod(shell.Tag, receipt.TemporaryCollection, ShellPriority);
                lines.Add($"actorpublish: remove shell temp mod -> {shellRemoved}");
            }
            if (receipt.TempMods.FirstOrDefault(t => t.Priority == FreezePriority) is { } freeze)
            {
                var removed = penumbra.RemoveTemporaryMod(freeze.Tag, receipt.TemporaryCollection, FreezePriority);
                lines.Add($"actorpublish: remove freeze temp mod -> {removed}");
            }
            var deleteEc = penumbra.DeleteTemporaryCollection(receipt.TemporaryCollection);
            lines.Add($"actorpublish: delete temporary collection {receipt.TemporaryCollection:D} -> {deleteEc}");
            tempDeleted = deleteEc is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing;
            if (redraw)
            {
                var sameActor = receipt.Identity.ObjectIndex >= 0 && receipt.Identity.ObjectIndex < objects.Length
                             && objects[receipt.Identity.ObjectIndex] is ICharacter c && c.IsValid()
                             && c.Address == receipt.Identity.GameObjectAddress;
                var redrawn = sameActor && penumbra.RedrawObject(receipt.Identity.ObjectIndex);
                lines.Add($"actorpublish: redraw actor #{receipt.Identity.ObjectIndex} -> {redrawn}"
                        + (sameActor ? "" : " (actor no longer at that address; skipped)"));
                if (redrawn)
                {
                    var idx = receipt.Identity.ObjectIndex;
                    deferredRedraws[idx] = (receipt.Identity.GameObjectAddress, Environment.TickCount64 + 900, "after rollback");
                    lines.Add($"actorpublish: scheduled settle redraw for actor #{idx} in ~900ms");
                }
            }
            // Output files are only read by the shell temp mod. Keep them for diagnosis; once the temp collection is gone
            // no live redirect references them. They live under %TEMP%\ProteusActorScope\out.
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Proteus] actorpublish rollback failed");
            lines.Add($"actorpublish: rollback threw {ex.GetType().Name}: {ex.Message}");
        }
        return tempDeleted;
    }

    /// <summary>
    /// Auto-refresh tick, called on the main/draw thread. Polls the bound mods' settings in each watched actor's ORIGINAL
    /// collection (Penumbra UI edits land there even while the actor draws with our temporary collection). When a
    /// setting changes: roll back that actor's old temp collection, wait for it to draw its original collection again,
    /// then capture/plan/compose/publish a new shell. If the new selection is -Omit-/disabled (plan not Go), the shell
    /// stays off but the watch remains, so selecting an overlay again republishes automatically without a manual on.
    /// Only bound-mod settings are polled: gear/meta changes while active still need a manual off/on.
    /// </summary>
    public List<string> AutoRefreshTick()
    {
        lock (gate)
        {
            var now = Environment.TickCount64;
            if (now < nextAutoRefreshTick) return [];
            nextAutoRefreshTick = now + 500;
            var lines = new List<string>();
            ProcessDeferredRedraws(now, lines);
            ProcessCompletedLoads(now, lines);
            if (active.Count == 0 && watches.Count == 0 && pending.Count == 0 && loading.Count == 0)
            {
                foreach (var l in lines) log.Information("[Proteus] {0}", l);
                return lines;
            }

            // 1) Detect actor/collection/gear/settings changes for active and watch-only sessions.
            foreach (var (idx, watch) in watches.ToList())
            {
                if (pending.ContainsKey(idx) || loading.ContainsKey(idx)) continue;
                var actorAlive = idx >= 0 && idx < objects.Length && objects[idx] is ICharacter ch && ch.IsValid()
                              && ch.Address == watch.GameObjectAddress;
                if (!actorAlive)
                {
                    if (active.TryGetValue(idx, out var goneReceipt))
                    {
                        lines.Add($"actorpublish: auto-refresh #{idx} — actor no longer at the captured address; rolling back");
                        if (!RollbackCore(goneReceipt, redraw: false, lines))
                        {
                            lines.Add($"actorpublish: auto-refresh #{idx} — rollback was not confirmed; keeping the active receipt/watch for retry");
                            continue;
                        }
                        active.Remove(idx);
                    }
                    watches.Remove(idx); pending.Remove(idx);
                    lines.Add($"actorpublish: auto-refresh #{idx} — actor gone/replaced; watch stopped");
                    continue;
                }
                var collNow = penumbra.GetCollectionForObject(idx);
                if (collNow is not { ObjectValid: true, Id: var collNowId } || collNowId == Guid.Empty)
                {
                    // Cannot verify the original collection this tick; do not misread that as a collection change.
                    continue;
                }
                if (IsBlockedByPlayerCollection(watch.OriginalCollection))
                {
                    if (active.TryGetValue(idx, out var blockedReceipt))
                    {
                        lines.Add($"actorpublish: auto-refresh #{idx} — original collection is now the local player's current collection (or cannot be verified); rolling back");
                        if (!RollbackCore(blockedReceipt, redraw: true, lines))
                        {
                            lines.Add($"actorpublish: auto-refresh #{idx} — rollback was not confirmed; keeping the current shell and watch for retry");
                            continue;
                        }
                        active.Remove(idx);
                    }
                    watches.Remove(idx); pending.Remove(idx);
                    lines.Add($"actorpublish: auto-refresh #{idx} — excluded: original collection is now the player's current collection; watch stopped");
                    continue;
                }
                // Penumbra's GetCollectionForObject returns the effective collection. Usually that stays the original even
                // while our temporary collection is drawn, but when the actor had NO permanent individual assignment (e.g.
                // it fell back to YAB after its old collection was deleted), AssignTemporaryCollection creates one and the
                // API reports our own temp. That is expected, not a collection move. The original is inaccessible through
                // this API while the temp is effective; only treat it as changed when the original collection vanished
                // or when the effective collection is something else (another assignment replaced/removed our temp).
                var ownTempActive = active.TryGetValue(idx, out var ownTempReceipt)
                                 && collNowId == ownTempReceipt.TemporaryCollection;
                bool collectionChanged;
                if (ownTempActive)
                {
                    var originals = penumbra.GetCollections();
                    collectionChanged = originals != null && !originals.ContainsKey(watch.OriginalCollection);
                    if (collectionChanged)
                        lines.Add($"actorpublish: auto-refresh #{idx} — original collection no longer exists while our temp is effective; rolling back");
                }
                else
                {
                    collectionChanged = collNowId != watch.OriginalCollection;
                    if (collectionChanged)
                        lines.Add($"actorpublish: auto-refresh #{idx} — original collection changed: now={collNow?.Name}({collNowId:D}), expected={watch.OriginalCollection:D}");
                }
                if (collectionChanged)
                {
                    if (active.TryGetValue(idx, out var movedReceipt))
                    {
                        lines.Add($"actorpublish: auto-refresh #{idx} — original collection changed; rolling back");
                        if (!RollbackCore(movedReceipt, redraw: true, lines))
                        {
                            lines.Add($"actorpublish: auto-refresh #{idx} — rollback was not confirmed; keeping the current shell and watch for retry");
                            continue;
                        }
                        active.Remove(idx);
                    }
                    watches.Remove(idx); pending.Remove(idx);
                    lines.Add($"actorpublish: auto-refresh #{idx} — original collection changed; watch stopped (auto-manager will rediscover)");
                    continue;
                }
                // Binding add/remove/update changes which mods this actor's worn pieces bring. The watch's frozen
                // BoundMods list is compared with the live binding store every tick, so a bind made while the piece is
                // already worn triggers the same rollback → settle → rebuild path as a gear or settings change.
                var wornNow = TryReadWornNow(idx);
                var gearFp = wornNow == null ? null : GearFingerprint(wornNow);
                // If the gear state cannot be read this tick, do not treat that as a change: a persistent null would
                // otherwise rebuild forever. Settings changes still trigger; the next readable tick compares gear.
                var gearChanged = gearFp != null && !string.Equals(gearFp, watch.GearFingerprint, StringComparison.Ordinal);
                var boundNow = wornNow == null
                    ? null
                    : ActorScopeProbe.MatchingModDirectories(wornNow, gearBindings.Bindings);
                var bindingChanged = boundNow != null && !SameBoundMods(watch.BoundMods, boundNow);
                var watchedMods = boundNow ?? watch.BoundMods;
                var settingsFp = BuildFingerprint(watch.OriginalCollection, watchedMods);
                var settingsChanged = !string.Equals(settingsFp, watch.Fingerprint, StringComparison.Ordinal);
                if (!gearChanged && !settingsChanged && !bindingChanged) continue;
                var reasonParts = new List<string>();
                if (gearChanged) reasonParts.Add("gear");
                if (bindingChanged) reasonParts.Add("binding");
                if (!bindingChanged && settingsChanged) reasonParts.Add("settings");
                var why = string.Join("+", reasonParts);
                if (active.TryGetValue(idx, out var receipt))
                {
                    lines.Add($"actorpublish: auto-refresh #{idx} — original {why} changed; rebuilding");
                    var tempGone = RollbackCore(receipt, redraw: true, lines);
                    if (!tempGone)
                    {
                        lines.Add($"actorpublish: auto-refresh #{idx} — rollback was not confirmed; keeping the current shell and watch");
                        continue;
                    }
                    active.Remove(idx);
                    watches[idx] = watch with
                    {
                        BoundMods = watchedMods.ToList(),
                        Fingerprint = settingsFp,
                        GearFingerprint = gearFp ?? watch.GearFingerprint,
                    };
                    pending[idx] = new PendingRefresh(watch.OriginalCollection, watch.GameObjectAddress, now + 600, 0);
                    lines.Add($"actorpublish: auto-refresh #{idx} — old shell removed; waiting for the original collection to settle");
                }
                else
                {
                    lines.Add($"actorpublish: auto-refresh #{idx} — original {why} changed while shell off; rebuilding");
                    watches[idx] = watch with
                    {
                        BoundMods = watchedMods.ToList(),
                        Fingerprint = settingsFp,
                        GearFingerprint = gearFp ?? watch.GearFingerprint,
                    };
                    pending[idx] = new PendingRefresh(watch.OriginalCollection, watch.GameObjectAddress, now + 100, 0);
                }
            }

            // 2) Pending rebuilds: capture fresh original state after the settle delay and publish again.
            foreach (var idx in pending.Keys.OrderBy(x => x).ToList())
            {
                if (loading.Count > 0) break;   // one background compose at a time; other rebuilds stay pending (slower but smooth)
                var p = pending[idx];
                if (now < p.DueAt) continue;
                if (active.ContainsKey(idx)) { pending.Remove(idx); continue; }
                if (IsBlockedByPlayerCollection(p.OriginalCollection))
                {
                    pending.Remove(idx);
                    watches.Remove(idx);
                    lines.Add($"actorpublish: auto-refresh #{idx} — excluded: original collection is now the player's current collection (or cannot be verified); pending cancelled");
                    continue;
                }
                var context = preflight.Capture(idx, out var captureError);
                if (context != null
                    && (context.Identity.GameObjectAddress != p.GameObjectAddress || context.CollectionId != p.OriginalCollection))
                {
                    pending.Remove(idx);
                    watches.Remove(idx);
                    lines.Add($"actorpublish: auto-refresh #{idx} — actor/collection identity changed "
                            + $"(expected 0x{p.GameObjectAddress:X} / {p.OriginalCollection:D}); watch stopped");
                    continue;
                }
                if (context == null || !context.DrawCollectionVerified || context.DrawCollectionId != context.CollectionId)
                {
                    var attempts = p.Attempts + 1;
                    if (attempts >= 10)
                    {
                        pending.Remove(idx);
                        watches.Remove(idx);
                        lines.Add($"actorpublish: auto-refresh #{idx} — original collection did not settle "
                                + $"({captureError ?? "draw collection still temporary"}); gave up; run '/proteus actorpublish on {idx}' when ready");
                    }
                    else pending[idx] = p with { Attempts = attempts, DueAt = now + 350 };
                    continue;
                }
                pending.Remove(idx);
                var evidence = ActorHostPreflight.EvidenceProblems(context);
                if (evidence.Count > 0)
                {
                    watches.Remove(idx);
                    lines.Add($"actorpublish: auto-refresh #{idx} — evidence gate failed; shell stays off, watch stopped (auto-manager will rediscover when eligible): {string.Join(" | ", evidence)}");
                    continue;
                }
                var plan = preflight.BuildPlannedPlan(context, out _, out _, out var planError);
                if (plan == null)
                {
                    var attempts = p.Attempts + 1;
                    if (attempts >= 10)
                    {
                        pending.Remove(idx);
                        watches.Remove(idx);
                        lines.Add($"actorpublish: auto-refresh #{idx} — could not resolve the original collection after 10 attempts "
                                + $"({planError}); gave up; run '/proteus actorpublish on {idx}' when ready");
                    }
                    else
                    {
                        pending[idx] = p with { Attempts = attempts, DueAt = now + 350 };
                    }
                    continue;
                }
                if (!plan.Go)
                {
                    var boundAtCapture = context.BoundModDirectories.ToList();
                    if (boundAtCapture.Count == 0)
                    {
                        watches.Remove(idx);
                        lines.Add($"actorpublish: auto-refresh #{idx} — no bound mods in the actor's original collection; shell stays off, watch stopped");
                        continue;
                    }
                    lines.Add($"actorpublish: auto-refresh #{idx} — original collection now has no enabled overlay; shell stays off (watch kept): "
                            + $"{planError ?? string.Join(" | ", plan?.Blockers ?? ["no plan"])}");
                    if (watches.TryGetValue(idx, out var nw))
                        watches[idx] = nw with
                        {
                            BoundMods = boundAtCapture,
                            Fingerprint = BuildFingerprint(nw.OriginalCollection, boundAtCapture),
                            GearFingerprint = GearFingerprint(context.Worn),
                        };
                    continue;
                }
                StartLoadLocked(idx, context, plan, fromAutoRefresh: true, NewLoadOutputRoot(idx));
                lines.Add($"actorpublish: auto-refresh #{idx} — original collection ready; background compose queued (UI stays responsive)");
            }

            foreach (var l in lines) log.Information("[Proteus] {0}", l);
            return lines;
        }
    }

    /// <summary>Publish background-composed loads whose worker finished; every live-state check happens here on the main
    /// thread. Inputs that changed while composing discard the output and let the watch/auto-manager rebuild.</summary>
    private void ProcessCompletedLoads(long now, List<string> lines)
    {
        if (loading.Count == 0) return;
        foreach (var idx in loading.Keys.ToList())
        {
            var e = loading[idx];
            if (!e.Task.IsCompleted) continue;
            loading.Remove(idx);
            if (e.Canceled)
            {
                TryDeleteDirectory(e.OutputRoot);
                lines.Add($"actorpublish: discarded canceled background load actor #{idx}");
                continue;
            }
            var outcome = e.Task.GetAwaiter().GetResult();
            if (outcome.Error != null)
            {
                log.Error(outcome.Error, "[Proteus] actorpublish background compose failed for #{0}", idx);
                TryDeleteDirectory(e.OutputRoot);
                lines.Add($"actorpublish: background compose failed actor #{idx}: {outcome.Error.GetType().Name}: {outcome.Error.Message}");
                NoteLocalResult(e.Context, false, 0, 0, $"{outcome.Error.GetType().Name}: {outcome.Error.Message}");
                continue;
            }
            var composition = outcome.Result!;
            // Full freshness revalidation on the main thread after the background compose: the actor may have moved,
            // changed gear/collection/options/meta/resources, or another temp assignment may have appeared while composing.
            // A fresh Capture + meta + resource fingerprint comparison is cheap compared to a wrong/stale publish.
            var fresh = preflight.Capture(idx, out _);
            var freshMeta = fresh != null ? penumbra.GetMetaManipulations(idx) : null;
            var sameAddress = fresh != null && fresh.Identity.GameObjectAddress == e.Context.Identity.GameObjectAddress;
            var sameCollection = fresh != null && fresh.CollectionId == e.Context.CollectionId;
            var drawSame = fresh != null && fresh.DrawCollectionVerified && fresh.DrawCollectionId == fresh.CollectionId;
            var gearSame = fresh != null && string.Equals(GearFingerprint(fresh.Worn), GearFingerprint(e.Context.Worn), StringComparison.Ordinal);
            var resourcesSame = fresh != null && string.Equals(ResourceFingerprint(fresh), e.ResourceFingerprint, StringComparison.Ordinal);
            var metaSame = freshMeta != null && string.Equals(freshMeta, e.MetaBlob, StringComparison.Ordinal);
            var settingsSame = fresh != null && string.Equals(BuildFingerprint(fresh.CollectionId, fresh.BoundModDirectories), e.SettingsFingerprint, StringComparison.Ordinal);
            var boundSame = fresh != null
                         && fresh.BoundModDirectories.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                              .SequenceEqual(e.Context.BoundModDirectories.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            if (!(sameAddress && sameCollection && drawSame && gearSame && resourcesSame && metaSame && settingsSame && boundSame))
            {
                TryDeleteDirectory(e.OutputRoot);
                lines.Add($"actorpublish: discarded background load actor #{idx} — inputs changed while composing "
                        + $"(address={sameAddress}, collection={sameCollection}, draw={drawSame}, gear={gearSame}, resources={resourcesSame}, meta={metaSame}, settings={settingsSame}, bound={boundSame})");
                if (e.FromAutoRefresh && watches.TryGetValue(idx, out var w))
                    watches[idx] = w with { Fingerprint = string.Empty };
                continue;
            }
            var request = new ActorHostPublishRequest { Context = e.Context, Plan = e.Plan, Composition = composition };
            var problems = Validate(request);
            if (problems.Count > 0)
            {
                TryDeleteDirectory(e.OutputRoot);
                lines.Add($"actorpublish: validation refused background load actor #{idx}: {string.Join(" | ", problems)}");
                NoteLocalResult(e.Context, false, 0, 0, string.Join(" | ", problems));
                if (e.FromAutoRefresh && watches.TryGetValue(idx, out var w2))
                    watches[idx] = w2 with { Fingerprint = string.Empty };
                continue;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var receipt = PublishCore(request, out var pubLines);
            lines.AddRange(pubLines);
            lines.Add($"actorpublish: background load actor #{idx} done (compose {outcome.ComposeMs}ms, publish {sw.ElapsedMilliseconds}ms, ok={receipt != null})");
        }
    }

    /// <summary>Main-thread follow-up redraw for actors old enough to have had Penumbra finish reloading after their
    /// temp collection/mod removal. Skips actors that are active or pending again, or whose slot/address changed.</summary>
    private void ProcessDeferredRedraws(long now, List<string> lines)
    {
        if (deferredRedraws.Count == 0) return;
        foreach (var idx in deferredRedraws.Keys.ToList())
        {
            var d = deferredRedraws[idx];
            if (now < d.DueAt) continue;
            deferredRedraws.Remove(idx);
            if (active.ContainsKey(idx) || pending.ContainsKey(idx) || loading.ContainsKey(idx)) continue;
            var alive = idx >= 0 && idx < objects.Length && objects[idx] is ICharacter ch && ch.IsValid()
                     && ch.Address == d.Address;
            if (!alive) continue;
            var ok = penumbra.RedrawObject(idx);
            lines.Add($"actorpublish: settle redraw actor #{idx} ({d.Reason}) -> {ok}");
        }
    }

    /// <summary>Public main-thread settle-redraw poll for the AutoManager's disabled/cleanup path (the master switch OFF
    /// must still complete already-scheduled rollback redraws; AutoRefreshTick is not called then).</summary>
    public List<string> TickDeferredRedraws()
    {
        lock (gate)
        {
            var lines = new List<string>();
            ProcessDeferredRedraws(Environment.TickCount64, lines);
            return lines;
        }
    }

    /// <summary>Fingerprint the bound mods' effective settings (enabled, priority, all option groups) in a collection.
    /// Read on the main/draw thread; includes any non-Cosmic group on those mods too.</summary>
    private string BuildFingerprint(Guid collection, IReadOnlyList<string> modDirs)
    {
        var parts = new List<string>();
        foreach (var mod in modDirs.OrderBy(m => m, StringComparer.OrdinalIgnoreCase))
        {
            var s = penumbra.GetModSettings(collection, mod);
            if (s is not { } v) { parts.Add($"{mod}|missing"); continue; }
            var opts = v.Options.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}={string.Join(",", kv.Value.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}");
            parts.Add($"{mod}|{v.Enabled}|{v.Priority}|{string.Join(";", opts)}");
        }
        return string.Join("\n", parts);
    }

    private WatchEntry NewWatch(ActorHostContext ctx)
        => new(ctx.CollectionId, ctx.Identity.GameObjectAddress, ctx.BoundModDirectories.ToList(),
            BuildFingerprint(ctx.CollectionId, ctx.BoundModDirectories), GearFingerprint(ctx.Worn));

    /// <summary>Canonical fingerprint of the actor's drawn equipment (non-zero slots only), compared each watch tick so
    /// a gear change triggers the same safe rollback → settle → capture/plan/compose/publish path as a settings change.</summary>
    private static string GearFingerprint(IReadOnlyDictionary<string, ulong> worn)
        => string.Join(";", worn.Where(kv => kv.Value != 0).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key}={kv.Value}"));

    /// <summary>Stable fingerprint of an actor context's resolved resource map + active materials, used to detect changes
    /// (other mods / gear resources / meta) while a background compose is running.</summary>
    private static string ResourceFingerprint(ActorHostContext ctx)
    {
        var parts = ctx.Resources.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => kv.Key + "=>" + string.Join(",", kv.Value.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        parts.Add("materials:" + string.Join(",", ctx.ActiveMaterialGamePaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)));
        return string.Join("\n", parts);
    }

    private string? CurrentGearFingerprint(int actorIndex)
        => TryReadWornNow(actorIndex) is { } worn ? GearFingerprint(worn) : null;

    private IReadOnlyDictionary<string, ulong>? TryReadWornNow(int actorIndex)
    {
        try
        {
            var state = glamourer.GetObjectState(actorIndex);
            if (state == null) return null;
            return GearBindingPlanner.ReadWorn(state, Array.Empty<string>(), Array.Empty<ulong>(), null);
        }
        catch { return null; }
    }

    /// <summary>Whether two bound-mod lists name the same set of mod directories (case-insensitive, order-independent).</summary>
    internal static bool SameBoundMods(IEnumerable<string> left, IEnumerable<string> right)
        => left.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(right.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

    /// <summary>Fail-closed guard for the local-player collection conflict: an actor drawing in the player's CURRENT
    /// collection (e.g. YAB while Joel is there) would also be read by the old local second-skin path. Actor-host must
    /// never publish/watch such an actor. If the local player's collection cannot be verified, treat it as blocked too.
    /// Manual Begin, the auto-manager and every watch/pending tick use this same predicate.</summary>
    private bool IsBlockedByPlayerCollection(Guid collection)
    {
        // M6/P2: once actor-host owns the local player, the old local second-skin path is suppressed, so the reason for
        // the M5 exclusion (old path reading the player's current collection) no longer applies. Fail-closed: only the
        // auto-manager sets this true after the suppression task reports ready.
        if (localTakeoverActive) return false;
        try
        {
            var local = penumbra.GetCollectionForObject(0);
            return local is not { ObjectValid: true, Id: var pid } || pid == Guid.Empty || pid == collection;
        }
        catch { return true; }
    }

    private static byte[]? ReadRawGameFile(string gamePath)
    {
        try { return Plugin.DataManager.GetFile(gamePath)?.Data; }
        catch { return null; }
    }

    /// <summary>
    /// Freeze aliases for lost IMC material-folder redirects: for each equipped top/dwn/glv/sho slot, read the game's
    /// own (pre-collection) IMC MaterialId for the drawn variant, then map that vanilla folder's material leaf to the
    /// actual file the original collection resolved it to. Only aliases for files the original collection loaded are
    /// emitted; the raw IMC lookup is injected so this is pure/testable.
    /// </summary>
    internal static Dictionary<string, string> BuildVariantAliases(ActorHostContext ctx,
        Func<string, int, ImcEntry?> rawImcLookup)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in ctx.SlotVariants)
        {
            if (slot.Suffix is not ("top" or "dwn" or "glv" or "sho")) continue;
            if (!ctx.Models.EquippedParts.TryGetValue(slot.Suffix, out var modelPath)) continue;
            if (rawImcLookup(modelPath, slot.Variant) is not { MaterialId: > 0 } entry) continue;
            var wantedFolder = $"v{entry.MaterialId:D4}";
            foreach (var (actual, gamePaths) in ctx.Resources)
            {
                if (!Path.IsPathRooted(actual) || !File.Exists(actual)) continue;
                foreach (var gamePath in gamePaths)
                {
                    var m = EquipmentMaterialRe.Match(gamePath.Replace('\\', '/'));
                    if (!m.Success || int.Parse(m.Groups[1].Value) != slot.SetId) continue;
                    if (string.Equals(m.Groups[2].Value, wantedFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    var alias = $"chara/equipment/e{slot.SetId:D4}/material/{wantedFolder}/{m.Groups[3].Value}";
                    result.TryAdd(alias, actual);
                }
            }
        }
        return result;
    }

    /// <summary>M2 freeze rule, extended to exclude every game path the shell redirects itself. Pure/testable.</summary>
    public static Dictionary<string, string> BuildFreezePaths(
        IReadOnlyDictionary<string, HashSet<string>> resourceMap, IEnumerable<string> excludedGamePaths)
    {
        var excluded = new HashSet<string>(excludedGamePaths.Select(p => p.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (resolved, gamePaths) in resourceMap)
        {
            if (!Path.IsPathRooted(resolved)) continue;
            foreach (var gamePath in gamePaths)
            {
                if (string.IsNullOrWhiteSpace(gamePath)) continue;
                var normalized = gamePath.Replace('\\', '/');
                if (excluded.Contains(normalized)) continue;
                if (string.Equals(resolved.Replace('\\', '/'), normalized, StringComparison.OrdinalIgnoreCase)) continue;
                result[normalized] = resolved;
            }
        }
        return result;
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) { log.Debug("[Proteus] actorpublish temp root cleanup: {0}", ex.Message); }
    }

    public void Dispose()
    {
        List<ActorHostPublishReceipt> receipts;
        lock (gate) { receipts = active.Values.OrderBy(r => r.Identity.ObjectIndex).ToList(); }
        foreach (var receipt in receipts)
        {
            try
            {
                var lines = new List<string>();
                var ok = RollbackCore(receipt, redraw: true, lines);
                foreach (var l in lines) log.Information("[Proteus] {0}", l);
                lock (gate) { if (ok) active.Remove(receipt.Identity.ObjectIndex); }
                if (!ok) log.Warning("[Proteus] actorpublish cleanup on unload incomplete for temp collection {0:D}", receipt.TemporaryCollection);
            }
            catch (Exception ex) { log.Error(ex, "[Proteus] actorpublish dispose cleanup failed for actor #{0}", receipt.Identity.ObjectIndex); }
        }
        lock (gate)
        {
            foreach (var idx in loading.Keys.ToList())
            {
                var lines = new List<string>();
                CancelLoadLocked(idx, lines);
                foreach (var l in lines) log.Information("[Proteus] {0}", l);
            }
            watches.Clear(); pending.Clear();
        }
    }
}
