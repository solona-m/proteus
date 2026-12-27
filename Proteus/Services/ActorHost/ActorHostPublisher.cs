using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
    private readonly object gate = new();
    // One independent publish per actor. Each receipt owns its own temp collection, freeze/shell temp mods and output root;
    // actors in different original collections (or even the same one) may be active at once.
    private readonly Dictionary<int, ActorHostPublishReceipt> active = new();

    public ActorHostPublisher(IObjectTable objects, PenumbraBridge penumbra, ActorHostPreflight preflight,
                              ActorHostComposer composer, IPluginLog log)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.preflight = preflight;
        this.composer = composer;
        this.log = log;
    }

    public bool IsActive { get { lock (gate) return active.Count > 0; } }

    public List<string> Status()
    {
        lock (gate)
        {
            if (active.Count == 0) return ["actorpublish: off (no active publish)"];
            var lines = active.Values.OrderBy(r => r.Identity.ObjectIndex)
                .Select(r => $"actorpublish: ON actor=#{r.Identity.ObjectIndex} {r.Identity.Name}; tempCollection={r.TemporaryCollection:D}; "
                           + $"tags=[{string.Join(", ", r.TempMods.Select(t => $"{t.Tag}@{t.Priority}"))}]; outputs={r.OutputFiles.Count}")
                .ToList();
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
            if (actorIndex <= 0)
                return ["actorpublish: refusing local player index 0; this slice publishes a non-local actor only"];
            var context = preflight.Capture(actorIndex, out var captureError);
            if (context == null) return [$"actorpublish: capture refused: {captureError}"];
            if (!context.DrawCollectionVerified || context.DrawCollectionId != context.CollectionId)
                return [$"actorpublish: #{actorIndex} already draws with {context.DrawCollectionName}({context.DrawCollectionId:D}) "
                      + "instead of its original collection; refusing to replace an existing temp/different assignment"];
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

    /// <summary>Clean up one actor's publish when <paramref name="actorIndex"/> is given, otherwise every active actor
    /// publish. Each receipt is independent: one failed deletion stays retryable while the others still clean up.</summary>
    public List<string> End(int? actorIndex = null)
    {
        lock (gate)
        {
            List<ActorHostPublishReceipt> targets;
            if (actorIndex is { } one)
            {
                if (!active.TryGetValue(one, out var found))
                    return [$"actorpublish: off (actor #{one} has no active publish)"];
                targets = [found];
            }
            else
            {
                targets = active.Values.OrderBy(r => r.Identity.ObjectIndex).ToList();
            }
            if (targets.Count == 0) return ["actorpublish: off (no active publish)"];

            var lines = new List<string>();
            foreach (var receipt in targets)
            {
                var idx = receipt.Identity.ObjectIndex;
                lines.Add($"actorpublish: cleaning up actor #{idx} ({receipt.Identity.Name})...");
                var tempGone = RollbackCore(receipt, redraw: true, lines);
                if (tempGone)
                {
                    active.Remove(idx);
                    lines.Add($"actorpublish: OFF — actor #{idx} returned to its original collection; "
                            + "temp mods/collection removed. Output files kept for diagnosis at " + receipt.OutputRoot);
                }
                else
                {
                    lines.Add($"actorpublish: WARNING — temporary collection deletion was not confirmed for actor #{idx}; "
                            + $"keeping that session — retry '/proteus actorpublish off {idx}'");
                }
            }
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
        return ValidationProblems(request, objects.Length, valid, address);
    }

    /// <summary>Pure validation gate; the live overload only reads the actor-table slot to fill the last three args.</summary>
    internal static List<string> ValidationProblems(ActorHostPublishRequest request, int currentLength,
        bool currentValid, nint currentAddress)
    {
        var errors = new List<string>();
        var ctx = request.Context;
        var c = request.Composition;
        if (!request.Plan.Go) errors.Add("plan is not Go");
        if (ctx.Identity.ObjectIndex <= 0)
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
            return null;
        }
        lines.Add($"actorpublish: original meta manipulations: {(originalMeta == null ? "unavailable" : $"{originalMeta.Length} chars")}");
        var (createEc, tempId) = penumbra.CreateTemporaryCollection(Identity, $"ProteusActorHost #{ctx.Identity.ObjectIndex}");
        if (createEc != PenumbraApiEc.Success || tempId == Guid.Empty)
        {
            lines.Add($"actorpublish: CreateTemporaryCollection -> {createEc}; nothing changed");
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
            return null;
        }
        // From here on keep active so a failed cleanup can be retried via '/proteus actorpublish off'.
        active[ctx.Identity.ObjectIndex] = receipt;

        if ((freezes.Count > 0 || originalMeta!.Length > 0)
            && !penumbra.SetTemporaryMod(receipt.TempMods[0].Tag, tempId, freezes, FreezePriority,
                manipString: originalMeta!))
        {
            lines.Add("actorpublish: freeze temp mod was refused");
            if (RollbackCore(receipt, redraw: true, lines)) active.Remove(ctx.Identity.ObjectIndex);
            return null;
        }

        var shellPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in composition.Redirects) shellPaths[gamePath] = file;
        if (!penumbra.SetTemporaryMod(receipt.TempMods[1].Tag, tempId, shellPaths, ShellPriority))
        {
            lines.Add("actorpublish: shell temp mod was refused");
            if (RollbackCore(receipt, redraw: true, lines)) active.Remove(ctx.Identity.ObjectIndex);
            return null;
        }

        var redrawn = penumbra.RedrawObject(ctx.Identity.ObjectIndex);
        lines.Add($"actorpublish: shell temp mod ON ({composition.Redirects.Count} redirects, priority {ShellPriority}); redrawn={redrawn}");
        if (!redrawn)
        {
            lines.Add("actorpublish: RedrawObject returned false; rolling back");
            if (RollbackCore(receipt, redraw: false, lines)) active.Remove(ctx.Identity.ObjectIndex);
            return null;
        }
        lines.Add("actorpublish: expected real Cosmic Bodysuit on this actor only; run '/proteus actorpublish off' to restore");
        return receipt;
    }

    public IReadOnlyList<string> Rollback(ActorHostPublishReceipt receipt)
    {
        lock (gate)
        {
            var lines = new List<string>();
            var gone = RollbackCore(receipt, redraw: true, lines);
            if (gone && active.TryGetValue(receipt.Identity.ObjectIndex, out var current) && ReferenceEquals(current, receipt))
                active.Remove(receipt.Identity.ObjectIndex);
            return lines;
        }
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
    }
}
