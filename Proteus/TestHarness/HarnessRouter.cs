using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.Services;

namespace Proteus.TestHarness;

/// <summary>
/// The harness's routes. Thin: each one checks its input, runs its game-touching part through the framework dispatcher
/// (abandoned, never run late, if the framework does not start it in time), and shapes the answer off the framework
/// thread. Game reads live in <see cref="IHarnessGame"/>, job logic in <see cref="RefitJob"/>/<see cref="RestoreJob"/>,
/// file work in <see cref="ModBackup"/>.
/// </summary>
internal sealed partial class HarnessRouter(HarnessJobs jobs, LogRing ring, SessionNames names, CaptureGate capture,
                                            int build, string buildStamp, Dalamud.Plugin.Services.IPluginLog log,
                                            HarnessChanges changes)
{
    /// <summary>Every route, for the docs test and 405's Allow header.</summary>
    internal static readonly IReadOnlyList<(string Method, string Path)> Routes =
    [
        ("GET", "/health"), ("GET", "/state"), ("GET", "/log"), ("GET", "/screenshot"), ("GET", "/hair-port"),
        ("POST", "/actions/refit"), ("POST", "/actions/restore"), ("POST", "/actions/shader-upgrade"),
        ("POST", "/actions/variant-repoint"), ("POST", "/actions/hair-port"), ("POST", "/actions/equip"),
        ("POST", "/actions/mod-settings"), ("POST", "/actions/put-back"), ("GET", "/bindings"),
        ("POST", "/actions/glamourer-apply"), ("POST", "/actions/binding-edit"), ("GET", "/jobs/{id}"),
        ("GET", "/studio"), ("GET", "/studio/pick-probe"), ("POST", "/actions/studio-open"), ("POST", "/actions/studio-set"), ("POST", "/actions/studio-drag"), ("POST", "/actions/studio-comb"), ("GET", "/studio/flow"), ("POST", "/actions/studio-shine"), ("POST", "/actions/studio-accessory"), ("POST", "/actions/studio-reconcile"), ("POST", "/actions/studio-switch"),
        ("GET", "/matcaps"), ("POST", "/actions/matcap-image"), ("POST", "/actions/matcap"), ("POST", "/actions/matcap-preview"),
        ("POST", "/actions/boot-rearm"), ("POST", "/actions/sidecar-edit"), ("GET", "/sidecar"), ("POST", "/actions/auto-refit"),
        ("POST", "/actions/output-lock"), ("POST", "/actions/shell-fault"), ("POST", "/actions/auto-redraw"),
        ("POST", "/actions/emote"), ("POST", "/actions/camera"), ("POST", "/actions/posedump"), ("POST", "/actions/install-mod"),
        ("POST", "/actions/old-bibo-skin"), ("POST", "/actions/show-accessories"), ("GET", "/bindings/gear"), ("POST", "/actions/gear-binding"),
    ];

    private IHarnessGame Game => jobs.Game;

    public async Task<HarnessResponse> Handle(HarnessRequest request)
    {
        try
        {
            string path = request.Path.TrimEnd('/');
            if (path.Length == 0) path = "/";
            string? routePath = path.StartsWith("/jobs/", StringComparison.Ordinal) && path.Length > 6 ? "/jobs/{id}" : path;
            var allowed = Routes.Where(r => r.Path == routePath).Select(r => r.Method).ToList();
            if (allowed.Count == 0) return HarnessResponse.Error(404, "not-found", $"no route {path}");
            if (!allowed.Contains(request.Method))
                return HarnessResponse.Error(405, "method-not-allowed", $"{routePath} takes {string.Join(", ", allowed)}",
                                             new Dictionary<string, string> { ["Allow"] = string.Join(", ", allowed) });

            return routePath switch
            {
                "/health" => await Health(),
                "/state" => await State(),
                "/log" => await Log(request),
                "/screenshot" => await Screenshot(request),
                "/actions/refit" => await Refit(request),
                "/actions/restore" => await Restore(request),
                "/actions/shader-upgrade" => await ShaderUpgradeAction(request),
                "/actions/variant-repoint" => await VariantRepointAction(request),
                "/actions/old-bibo-skin" => await OldBiboSkinAction(request),
                "/actions/show-accessories" => await ShowAccessoriesAction(request),
                "/hair-port" => await HairPortView(request),
                "/actions/hair-port" => await HairPortAction(request),
                "/actions/equip" => await Equip(request),
                "/actions/mod-settings" => await ModSettings(request),
                "/actions/put-back" => await PutBack(request),
                "/studio" => await StudioView(),
                "/studio/pick-probe" => await StudioPickProbe(request),
                "/actions/studio-open" => await StudioOpen(request),
                "/actions/studio-set" => await StudioSet(request),
                "/actions/studio-drag" => await StudioDrag(request),
                "/actions/studio-comb" => await StudioComb(request),
                "/studio/flow" => await StudioFlow(request),
                "/actions/studio-shine" => await StudioShine(request),
                "/actions/studio-accessory" => await StudioAccessoryAction(request),
                "/actions/studio-reconcile" => await StudioPartsAction(request, StudioPartsJob.Kind.Reconcile),
                "/actions/studio-switch" => await StudioPartsAction(request, StudioPartsJob.Kind.Switch),
                "/bindings" => await BindingsView(request),
                "/actions/glamourer-apply" => await GlamourerApply(request),
                "/actions/binding-edit" => await BindingEdit(request),
                "/bindings/gear" => await GearBindingsView(request),
                "/actions/gear-binding" => await GearBindingAction(request),
                "/matcaps" => await MatcapsView(request),
                "/actions/matcap-image" => await MatcapImageAction(request),
                "/actions/matcap" => await MatcapAction(request),
                "/actions/matcap-preview" => await MatcapPreviewAction(request),
                "/actions/boot-rearm" => await BootRearm(request),
                "/actions/sidecar-edit" => await SidecarEdit(request),
                "/sidecar" => await SidecarView(request),
                "/actions/auto-refit" => await AutoRefitAction(request),
                "/actions/output-lock" => OutputLockAction(request),
                "/actions/shell-fault" => await ShellFaultAction(request),
                "/actions/auto-redraw" => await AutoRedrawAction(request),
                "/actions/emote" => await EmoteAction(request),
                "/actions/camera" => await CameraAction(request),
                "/actions/posedump" => await PoseDumpAction(request),
                "/actions/install-mod" => await InstallModAction(request),
                _ => Job(path["/jobs/".Length..]),
            };
        }
        catch (FrameworkTimeoutException)
        {
            return HarnessResponse.Error(503, "framework-timeout", "the game's framework did not run the request in time (a loading screen?); try again");
        }
        catch (Exception e)
        {
            log.Warning(e, "[Proteus] test harness: {0} {1} failed", request.Method, request.Path);
            return HarnessResponse.Error(500, "internal", e.GetType().Name);
        }
    }

    private Task<T> OnFramework<T>(Func<T> work) => jobs.Dispatcher.RunAsync(work, jobs.Timings.FrameworkStart);

    /// <summary>JSON with every path's Windows user name scrubbed.</summary>
    private static HarnessResponse Scrubbed<T>(int status, T value)
        => new(status, "application/json; charset=utf-8",
               Encoding.UTF8.GetBytes(LogAnonymizer.Scrub(Encoding.UTF8.GetString(HarnessJson.Bytes(value)))));

    private async Task<HarnessResponse> Health()
    {
        var h = await OnFramework(Game.Health);
        return HarnessResponse.Json(200, new
        {
            ok = true, harness = 1, session = jobs.Session, build, buildStamp, penumbra = h.Penumbra,
            loggedIn = h.LoggedIn, pluginEnabled = h.PluginEnabled,
        });
    }

    private async Task<HarnessResponse> State()
    {
        var (s, harnessChanges, qa, poseView) = await OnFramework(() => (Game.State(), changes.View(), QaState(), changes.PoseView()));
        var recovery = Game.RecoveryState();
        var models = ModelJoin.Join(s.Loaded, s.ResourceMap, s.ModsRoot);
        var c = s.Compositor;
        var a = s.AutoRefit;
        return Scrubbed(200, new
        {
            session = jobs.Session,
            character = s.Character,
            collection = s.CollectionId is { } id ? new { id } : null,
            // Penumbra's object lookup next to the collection it drew the player with: ids only (CN-client fallback).
            collectionProbe = s.CollectionProbe is { } cp
                ? new { objectValid = cp.ObjectValid, individualSet = cp.IndividualSet, effectiveId = cp.EffectiveId,
                        drawnId = cp.DrawnId, drawnOutcome = cp.Outcome, fallbackId = cp.FallbackId }
                : null,
            models,
            materials = GearMaterials(s.ResourceMap),
            compositor = new
            {
                phase = CompositorPhase.Of(c), inFlight = c.InFlight, epoch = c.Epoch,
                pendingTriggers = c.PendingTriggers + c.Pending, pendingReasons = c.PendingReasons,
                lastResult = s.LastResult is { } r
                    ? new { success = r.Success, error = r.ErrorMessage is { } err ? names.Scrub(err) : null, texturesPatched = r.TexturesPatched,
                            overlayModsUsed = r.OverlayModsUsed, epoch = r.Epoch, at = r.Timestamp }
                    : null,
                lastRefresh = s.LastRefresh is { } t ? new { outcome = t.Outcome, totalMs = t.TotalMs, spans = t.Spans, at = t.AtUtc } : null,
                boot = qa.Boot,
                // Issue sweep D: the write-retry latch, the drawn check's steps, the shell and move faults. No names.
                recovery,
            },
            collections = qa.Collections,
            io = qa.Io,
            leftoverSidecar = qa.LeftoverSidecar,
            redraws = new { count = Game.RedrawCount, lastAtUtc = Game.LastRedrawUtc },
            autoRefit = new
            {
                // Free text the plugin wrote: the session names come out as they do from /log.
                busy = a.Busy, failed = a.View.Failed, message = names.Scrub(a.View.Message),
                pending = new { running = a.Activity.Running, queued = a.Activity.Queued, walkDue = a.Activity.WalkDue,
                                undoing = a.Activity.Undoing },
                enabled = qa.AutoRefitEnabled,
                bodyIndex = qa.BodyIndex,
            },
            shaderUpgrade = ShaderUpgradeBlock(Game.ShaderUpgrade(), names),
            variantRepoint = VariantRepointBlock(Game.VariantRepoint()),
            oldBiboSkin = OldBiboSkinBlock(Game.OldBiboSkin()),
            showAccessories = ShowAccessoriesBlock(Game.ShowAccessories()),
            hairPort = HairPortBlock(Game.HairPort(), names),
            job = jobs.Current?.View(),
            gear = GearBlock(s.Gear),
            harnessChanges,
            // Each overlay row matcap's outcome in the last composite; mod folder and image names, scrubbed with the rest.
            shellMatcaps = Game.ShellMatcaps().Select(m => new
            {
                mod = m.ModDirectory, group = m.Group, option = m.Option, row = m.Row, sub = m.Sub, image = m.Image,
                status = m.Status, rowTexels = m.RowTexels, cutTexels = m.CutTexels, triangles = m.Triangles,
            }).ToList(),
            pose = poseView.Pose,
            camera = poseView.Camera,
        });
    }

    /// <summary>
    /// The player's gear materials in <c>/state</c>: each equipment or accessory material game path and the file Penumbra
    /// resolves it to (prefixes stripped), from the resource map <c>/state</c> already read on the framework thread — what
    /// a row matcap's cut copy is checked by. Paths only (scrubbed with the rest); empty when Penumbra can't be read.
    /// </summary>
    internal static object GearMaterials(IReadOnlyDictionary<string, HashSet<string>>? map) =>
        (map ?? new Dictionary<string, HashSet<string>>())
            .SelectMany(kv => kv.Value.Where(Proteus.Services.ShaderUpgradePlan.IsGearMaterial)
                                      .Select(gp => (GamePath: gp, Resolved: Proteus.Services.ShaderUpgradePlan.StripPenumbraPrefix(kv.Key))))
            .OrderBy(x => x.GamePath, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Resolved, StringComparer.OrdinalIgnoreCase)
            .Select(x => new { gamePath = x.GamePath, resolved = x.Resolved })
            .ToList();

    /// <summary>The ten slots in <c>/state</c>, in slot order: item and dyes (null when unreadable), set/variant for a custom id.</summary>
    internal static object GearBlock(IReadOnlyDictionary<string, Worn>? gear)
        => HarnessGear.Slots.Select(slot =>
        {
            Worn? w = gear != null && gear.TryGetValue(slot, out var v) ? v : null;
            var decoded = w is { } x ? HarnessGear.TryDecode(x.Item) : null;
            return new
            {
                slot, item = w?.Item, dyes = w is { } d ? new int[] { d.Dye1, d.Dye2 } : null,
                set = decoded?.Set, variant = decoded?.Variant,
            };
        }).ToList();

    /// <summary>The gear shader upgrade in <c>/state</c>: read-only, scrubbed with the rest.</summary>
    internal static object ShaderUpgradeBlock(ShaderUpgradeWatcher.View v, SessionNames names) => new
    {
        enabled = v.Enabled, busy = v.Busy, waiting = v.Waiting, awaitingRedraw = v.AwaitingRedraw, maskGloss = v.MaskGloss,
        upgraded = v.UpgradedList.Select(u => new
        {
            gamePath = u.GamePath, modDir = u.ModDir, file = u.File, form = u.Form,
            mask = u.MaskGamePath is { } mg ? new { gamePath = mg, file = u.MaskFile } : null,
        }),
        left = v.LeftList.Select(l => new { gamePath = l.GamePath, source = l.Source, reason = l.Reason }),
        masks = new { memoHits = v.MemoHits, decodes = v.Decodes },
        lastRun = RunBlock(v.LastRun, names),
        // The last "Undo for what I'm wearing", kept through the walks after it (what the Settings result line shows).
        lastUndo = RunBlock(v.LastUndo, names),
    };

    private static object? RunBlock(ShaderUpgradeWatcher.RunInfo? run, SessionNames names) => run is { } r
        ? new { kind = r.Kind, modsChanged = r.ModsChanged, filesChanged = r.FilesChanged, restored = r.Restored,
                kept = r.Kept, refused = r.Refused, reloaded = r.Reloaded, redrawRequested = r.RedrawRequested,
                atUtc = r.AtUtc,
                // An undo's refusals (mod-relative paths only); free text, so scrubbed like autoRefit's.
                message = names.Scrub(r.Message) }
        : null;

    /// <summary>The automatic hair path in <c>/state</c>: read-only, folder names only, scrubbed with the rest.</summary>
    internal static object HairPortBlock(HairPortInfo h, SessionNames names) => new
    {
        autoFit = h.AutoFit, earless = h.Earless, busy = h.Busy,
        worn = new
        {
            gamePath = h.View.Worn, modDir = h.View.ModRoot is { } root ? Path.GetFileName(root) : null, ported = h.View.Ported,
            portsInMod = h.View.PortsInMod, busy = h.View.Busy, message = names.Scrub(h.View.Message), failed = h.View.Failed,
            earless = h.View.Earless, warning = names.Scrub(h.View.Warning),
        },
        check = new
        {
            running = h.Scan.Running, owed = h.CheckOwed, done = h.Scan.Done, total = h.Scan.Total,
            race = h.Scan.Race > 0 ? HairPortJob.RaceCode(h.Scan.Race) : null, message = names.Scrub(h.Scan.Message),
            rows = h.Scan.List.Select(r => new
            {
                id = r.Id, modDir = r.ModDir, targetGamePath = r.TargetGamePath, state = r.State,
                message = names.Scrub(r.Message),
            }),
            lastFitted = h.Scan.Last.Count,
        },
    };

    /// <summary>
    /// The Studio's "Port to all races" rows for a mod's hairstyle, read-only: <c>?mod=&lt;folder&gt;&amp;hair=&lt;hair
    /// model game path&gt;</c>.
    /// </summary>
    private async Task<HarnessResponse> HairPortView(HarnessRequest request)
    {
        if (!request.Query.TryGetValue("mod", out var mod) || mod is not { Length: > 0 })
            return HarnessResponse.Error(400, "invalid-field", "mod is required");
        if (!request.Query.TryGetValue("hair", out var hair) || ParseHair(hair) == null)
            return HarnessResponse.Error(400, "invalid-field", "hair must be a hair model's game path (chara/human/cNNNN/obj/hair/hNNNN/model/cNNNNhNNNN_hir.mdl)");
        var (dir, mods, error) = await OnFramework(() => FindModOnFramework(mod));
        if (error != null) return error;
        var (view, refused) = HairPortJob.Read(Game, Path.Combine(mods!.ModsRoot, dir!), dir!, hair, names);
        return refused ?? Scrubbed(200, view);
    }

    /// <summary>A hair model's game path, with either slash; null for anything else.</summary>
    internal static string? ParseHair(string? hair)
        => hair is { Length: > 0 } && HairPortPlan.Parse(hair.Replace('\\', '/')) != null ? hair : null;

    /// <summary>The races asked for, as playable race codes "c0101", de-duplicated in the order asked.</summary>
    internal static (List<ushort>? Races, string? Error) ParseRaces(JsonElement races, string field = "races")
    {
        if (races.ValueKind != JsonValueKind.Array || races.GetArrayLength() == 0)
            return (null, $"{field} must be a non-empty array of race codes like \"c0101\"");
        var list = new List<ushort>();
        foreach (var item in races.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } raw
                || raw.Length != 5 || (raw[0] is not ('c' or 'C')) || !ushort.TryParse(raw[1..], System.Globalization.NumberStyles.None,
                                                                                       System.Globalization.CultureInfo.InvariantCulture, out var race)
                || !HairPortPlan.Playable(race))
                return (null, $"'{item}' is not a playable race code like \"c0101\"");
            if (!list.Contains(race)) list.Add(race);
        }
        return (list, null);
    }

    /// <summary>
    /// The Studio's Port (<c>races</c>, those also in <c>ears</c> on their line "with ears" and those in <c>both</c> on both, or its default ticks) or Remove ports (<c>remove: true</c>) for a mod's hairstyle,
    /// as a job, after a backup.
    /// </summary>
    private async Task<HarnessResponse> HairPortAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "mod", "hair", "races", "ears", "both", "remove");
        if (bad != null) return bad;
        string? mod = OptionalString(body, "mod", out bad);
        if (bad != null) return bad;
        if (mod == null) return HarnessResponse.Error(400, "invalid-field", "mod is required");
        if (!body.TryGetProperty("hair", out var hairValue) || hairValue.ValueKind != JsonValueKind.String
            || ParseHair(hairValue.GetString()) is not { } hair)
            return HarnessResponse.Error(400, "invalid-field", "hair must be a hair model's game path (chara/human/cNNNN/obj/hair/hNNNN/model/cNNNNhNNNN_hir.mdl)");
        List<ushort>? races = null;
        if (body.TryGetProperty("races", out var racesValue))
        {
            (races, var error) = ParseRaces(racesValue);
            if (races == null) return HarnessResponse.Error(400, "invalid-field", error!);
        }
        var lines = races?.ToDictionary(r => r, _ => HairLines.Plain);
        foreach (var (field, line) in new[] { ("ears", HairLines.Ears), ("both", HairLines.Both) })
        {
            if (!body.TryGetProperty(field, out var value)) continue;
            var (list, error) = ParseRaces(value, field);
            if (list == null) return HarnessResponse.Error(400, "invalid-field", error!);
            foreach (ushort r in list)
            {
                if (!HairPortBaker.HasEars(r) || lines?.ContainsKey(r) != true)
                    return HarnessResponse.Error(400, "invalid-field", $"{field}: c{r:D4} must be a Miqo'te race that is also in races");
                if (lines[r] != HairLines.Plain)
                    return HarnessResponse.Error(400, "invalid-field", $"{field}: c{r:D4} is in ears already; give one or the other");
                lines[r] = line;
            }
        }
        bool remove = false;
        if (body.TryGetProperty("remove", out var removeValue))
        {
            if (removeValue.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "remove must be true");
            remove = true;
        }
        if (remove && races != null) return HarnessResponse.Error(400, "invalid-field", "give races or remove, not both");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (dir, mods, error) = await OnFramework(() => CheckOnFramework(mod));
            if (error != null) return error;
            string modRoot = Path.Combine(mods!.ModsRoot, dir!);
            if (HairBusy("hair-port", modRoot) is { } busy) return busy;
            var job = new HarnessJob(HarnessJobs.NewJobId(), remove ? "hair-remove" : "hair-port", dir!);
            var args = new HairPortJob.Args(dir!, modRoot, hair, lines, remove);
            _ = jobs.Start(job, j => HairPortJob.Run(jobs, j, args));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, modDir = dir, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>
    /// The hair watcher's refusal, read off the framework thread after the folder hop. A hair port waits while the watcher
    /// works or owes a check (one would write into it soon). A refit or restore waits only for a hair mod, and only while
    /// the watcher works now: an owed check can stay owed for minutes, and a garment mod never collides with a hair write.
    /// </summary>
    private HarnessResponse? HairBusy(string kind, string modRoot)
    {
        var hair = Game.HairPort();
        if (kind == "hair-port")
            return hair.Busy
                ? HarnessResponse.Error(409, "hair-port-busy", "the hair watcher is examining, checking or owes a check; wait for /state hairPort.busy == false")
                : null;
        return hair.Working && Game.IsHairMod(modRoot)
            ? HarnessResponse.Error(409, "hair-port-busy", "this is a hair mod and the hair watcher is examining or checking; "
                                                         + "wait for /state hairPort.worn.busy and hairPort.check.running to be false")
            : null;
    }

    /// <summary>
    /// The gear shader upgrade, for QA (which cannot click Settings): switch it, choose this session's mask strategy, or
    /// start "Undo for what I'm wearing" (optionally without declining, so QA leaves nothing behind) or "Upgrade what I'm
    /// wearing now". Every field is validated before anything changes.
    /// </summary>
    private async Task<HarnessResponse> ShaderUpgradeAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "enabled", "maskGloss", "undoWorn", "decline", "upgradeWornNow");
        if (bad != null) return bad;
        bool? enabled = null;
        string? gloss = null;
        bool undoWorn = false, upgradeNow = false, decline = true;
        if (body.TryGetProperty("enabled", out var e))
        {
            if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "enabled must be true or false");
            enabled = e.GetBoolean();
        }
        if (body.TryGetProperty("maskGloss", out var g))
        {
            if (g.ValueKind != JsonValueKind.String || ShaderUpgradeWatcher.ParseGloss(g.GetString()) == null)
                return HarnessResponse.Error(400, "invalid-field", "maskGloss must be one of inverse-specular, low, mid");
            gloss = g.GetString();
        }
        if (body.TryGetProperty("undoWorn", out var u))
        {
            if (u.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "undoWorn must be true");
            undoWorn = true;
        }
        if (body.TryGetProperty("upgradeWornNow", out var n))
        {
            if (n.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "upgradeWornNow must be true");
            upgradeNow = true;
        }
        if (body.TryGetProperty("decline", out var d))
        {
            if (!undoWorn) return HarnessResponse.Error(400, "invalid-field", "decline goes with undoWorn");
            if (d.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "decline must be true or false");
            decline = d.GetBoolean();
        }
        if (undoWorn && upgradeNow) return HarnessResponse.Error(400, "invalid-field", "give undoWorn or upgradeWornNow, not both");
        if (enabled == null && gloss == null && !undoWorn && !upgradeNow)
            return HarnessResponse.Error(400, "invalid-field", "give enabled, maskGloss, undoWorn or upgradeWornNow");

        if (undoWorn || upgradeNow)
        {
            var started = await OnFramework(() =>
            {
                if (Game.AutoRefit().Busy) return false;
                if (enabled != null || gloss != null) Game.SetShaderUpgrade(enabled, gloss);
                return Game.StartShaderUpgradeRun(undoWorn, decline);
            });
            return started
                ? HarnessResponse.Json(202, new { started = true })
                : HarnessResponse.Error(409, "busy", "the shader upgrade or auto refit is working; wait for /state shaderUpgrade.busy == false");
        }
        var (on, now) = await OnFramework(() => Game.SetShaderUpgrade(enabled, gloss));
        return HarnessResponse.Json(200, new { enabled = on, maskGloss = now });
    }

    /// <summary>"Gear variants" in <c>/state</c>: read-only, scrubbed with the rest.</summary>
    internal static object VariantRepointBlock(VariantRepointWatcher.View v) => new
    {
        enabled = v.Enabled, busy = v.Busy, waiting = v.Waiting, awaitingRedraw = v.AwaitingRedraw,
        worn = v.WornList.Select(w => new
        {
            modDir = w.ModDir, item = w.Item, variant = w.Variant, effectiveMaterialId = w.EffectiveMaterialId,
            loadedFolder = w.LoadedFolder,
        }),
        repointed = v.RepointedList.Select(r => new
        {
            modDir = r.ModDir, item = r.Item, materialId = r.MaterialId, folders = r.Folders, variants = r.Variants,
            legacyImcVariants = r.LegacyList,
        }),
        left = v.LeftList.Select(l => new { modDir = l.ModDir, item = l.Item, reason = l.Reason }),
        lastRun = v.LastRun is { } r
            ? new { kind = r.Kind, modsChanged = r.ModsChanged, foldersWritten = r.FoldersWritten, removed = r.Removed,
                    kept = r.Kept, refused = r.Refused, reloaded = r.Reloaded, redrawRequested = r.RedrawRequested,
                    nothingRecorded = r.NothingRecorded, atUtc = r.AtUtc }
            : null,
    };

    /// <summary>
    /// "Gear variants", for QA (which cannot click Settings): switch it, or start "Undo for what I'm wearing" (optionally
    /// without declining, so QA leaves nothing behind) or "Repoint what I'm wearing now". Every field is validated
    /// before anything changes.
    /// </summary>
    private async Task<HarnessResponse> VariantRepointAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "enabled", "undoWorn", "decline", "repointWornNow");
        if (bad != null) return bad;
        bool? enabled = null;
        bool undoWorn = false, repointNow = false, decline = true;
        if (body.TryGetProperty("enabled", out var e))
        {
            if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "enabled must be true or false");
            enabled = e.GetBoolean();
        }
        if (body.TryGetProperty("undoWorn", out var u))
        {
            if (u.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "undoWorn must be true");
            undoWorn = true;
        }
        if (body.TryGetProperty("repointWornNow", out var n))
        {
            if (n.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "repointWornNow must be true");
            repointNow = true;
        }
        if (body.TryGetProperty("decline", out var d))
        {
            if (!undoWorn) return HarnessResponse.Error(400, "invalid-field", "decline goes with undoWorn");
            if (d.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "decline must be true or false");
            decline = d.GetBoolean();
        }
        if (undoWorn && repointNow) return HarnessResponse.Error(400, "invalid-field", "give undoWorn or repointWornNow, not both");
        if (enabled == null && !undoWorn && !repointNow)
            return HarnessResponse.Error(400, "invalid-field", "give enabled, undoWorn or repointWornNow");

        if (undoWorn || repointNow)
        {
            var started = await OnFramework(() =>
            {
                if (Game.AutoRefit().Busy || Game.VariantRepointBlocked()) return false;
                if (enabled is { } on) Game.SetVariantRepoint(on);
                return Game.StartVariantRepointRun(undoWorn, decline);
            });
            return started
                ? HarnessResponse.Json(202, new { started = true })
                : HarnessResponse.Error(409, "busy", "gear variants, the shader upgrade or auto refit is working; wait for /state variantRepoint.busy == false");
        }
        var now = await OnFramework(() => Game.SetVariantRepoint(enabled!.Value));
        return HarnessResponse.Json(200, new { enabled = now });
    }

    /// <summary>
    /// "Old Bibo skin" in <c>/state</c>: read-only. Files are shown inside their mod (a mod folder and the path below
    /// it), never as a full path.
    /// </summary>
    internal static object OldBiboSkinBlock(VariantRepointWatcher.OldBiboView v) => new
    {
        enabled = v.Enabled, busy = v.Busy, waiting = v.Waiting, awaitingRedraw = v.AwaitingRedraw,
        renamed = v.RenamedList.Select(r => new
        {
            modDir = r.ModDir, file = r.File, gamePaths = r.GamePaths,
            names = r.Names.Select(n => new
            {
                from = n.From, to = n.To,
                served = n.Served is { } s ? new { gamePath = s.GamePath, modDir = s.ModDir, file = InsideMod(s.File, s.ModDir) } : null,
            }),
            vote = VoteBlock(r.Vote),
        }),
        left = v.LeftList.Select(l => new { modDir = l.ModDir, file = l.File, reason = l.Reason, vote = VoteBlock(l.Vote) }),
        lastRun = v.LastRun is { } r
            ? new { kind = r.Kind, modsChanged = r.ModsChanged, filesChanged = r.FoldersWritten, restored = r.Removed,
                    kept = r.Kept, refused = r.Refused, reloaded = r.Reloaded, redrawRequested = r.RedrawRequested,
                    nothingRecorded = r.NothingRecorded, atUtc = r.AtUtc, message = r.Message }
            : null,
    };

    private static object? VoteBlock(Services.OldBiboSkin.OldBiboSkinFit.Vote? vote) => vote is { } x
        ? new { matched = x.Matched, bibo = x.Bibo, gen3 = x.Gen3, vertices = x.Vertices, size = x.Size, medianNearM = x.MedianNearM }
        : null;

    /// <summary>The part of <paramref name="file"/> below its mod folder, or its name alone: never a full path.</summary>
    internal static string InsideMod(string file, string? modDir)
    {
        var p = file.Replace('\\', '/');
        if (modDir != null)
        {
            var at = p.IndexOf("/" + modDir + "/", StringComparison.OrdinalIgnoreCase);
            if (at >= 0) return p[(at + modDir.Length + 2)..];
        }
        return System.IO.Path.GetFileName(p);
    }

    /// <summary>
    /// "Old Bibo skin", for QA: switch it, or start "Undo for what I'm wearing" (optionally without declining, so QA leaves
    /// nothing behind) or "Fix what I'm wearing now". It shares the Gear variants walk, so either answers 409 while the
    /// other runs. Every field is validated before anything changes.
    /// </summary>
    private async Task<HarnessResponse> OldBiboSkinAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "enabled", "undoWorn", "decline", "fixWornNow");
        if (bad != null) return bad;
        bool? enabled = null;
        bool undoWorn = false, fixNow = false, decline = true;
        if (body.TryGetProperty("enabled", out var e))
        {
            if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "enabled must be true or false");
            enabled = e.GetBoolean();
        }
        if (body.TryGetProperty("undoWorn", out var u))
        {
            if (u.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "undoWorn must be true");
            undoWorn = true;
        }
        if (body.TryGetProperty("fixWornNow", out var n))
        {
            if (n.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "fixWornNow must be true");
            fixNow = true;
        }
        if (body.TryGetProperty("decline", out var d))
        {
            if (!undoWorn) return HarnessResponse.Error(400, "invalid-field", "decline goes with undoWorn");
            if (d.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "decline must be true or false");
            decline = d.GetBoolean();
        }
        if (undoWorn && fixNow) return HarnessResponse.Error(400, "invalid-field", "give undoWorn or fixWornNow, not both");
        if (enabled == null && !undoWorn && !fixNow)
            return HarnessResponse.Error(400, "invalid-field", "give enabled, undoWorn or fixWornNow");

        if (undoWorn || fixNow)
        {
            var started = await OnFramework(() =>
            {
                if (Game.AutoRefit().Busy || Game.VariantRepointBlocked()) return false;
                if (enabled is { } on) Game.SetOldBiboSkin(on);
                return Game.StartOldBiboSkinRun(undoWorn, decline);
            });
            return started
                ? HarnessResponse.Json(202, new { started = true })
                : HarnessResponse.Error(409, "busy", "the Gear variants walk (old Bibo skin), the shader upgrade or auto refit is working; wait for /state oldBiboSkin.busy == false");
        }
        var now = await OnFramework(() => Game.SetOldBiboSkin(enabled!.Value));
        return HarnessResponse.Json(200, new { enabled = now });
    }

    /// <summary>"Show necklaces and bracelets" in <c>/state</c>: read-only, mod folder names only.</summary>
    internal static object ShowAccessoriesBlock(VariantRepointWatcher.ShowView v) => new
    {
        enabled = v.Enabled, busy = v.Busy, waiting = v.Waiting, awaitingLoad = v.AwaitingList,
        shown = v.ShownList.Select(s => new { modDir = s.ModDir, item = s.Item, necklace = s.Necklace, bracelets = s.Bracelets }),
        left = v.LeftList.Select(l => new { modDir = l.ModDir, item = l.Item, slot = l.Slot, reason = l.Reason }),
        stillHidden = v.StillHiddenList.Select(h => new { slot = h.Slot, by = h.By }),
        lastRun = v.LastRun is { } r
            ? new { kind = r.Kind, modsChanged = r.ModsChanged, entriesWritten = r.EntriesWritten, removed = r.Removed,
                    kept = r.Kept, refused = r.Refused, reloaded = r.Reloaded,
                    reveal = r.Reveal switch { Reveal.InPlace => "in-place", Reveal.Redraw => "redraw", _ => "none" },
                    entrySeen = r.EntrySeen, rehost = r.Rehost, nothingRecorded = r.NothingRecorded, atUtc = r.AtUtc,
                    message = r.Message }
            : null,
    };

    /// <summary>
    /// "Show necklaces and bracelets", for QA: switch it, or start "Undo for what I'm wearing" (optionally without declining)
    /// or "Show for what I'm wearing now". It shares the Gear variants walk, so it answers 409 while that runs. Every field is
    /// validated before anything changes.
    /// </summary>
    private async Task<HarnessResponse> ShowAccessoriesAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "enabled", "undoWorn", "decline", "showWornNow");
        if (bad != null) return bad;
        bool? enabled = null;
        bool undoWorn = false, showNow = false, decline = true;
        if (body.TryGetProperty("enabled", out var e))
        {
            if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "enabled must be true or false");
            enabled = e.GetBoolean();
        }
        if (body.TryGetProperty("undoWorn", out var u))
        {
            if (u.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "undoWorn must be true");
            undoWorn = true;
        }
        if (body.TryGetProperty("showWornNow", out var n))
        {
            if (n.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "showWornNow must be true");
            showNow = true;
        }
        if (body.TryGetProperty("decline", out var d))
        {
            if (!undoWorn) return HarnessResponse.Error(400, "invalid-field", "decline goes with undoWorn");
            if (d.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "decline must be true or false");
            decline = d.GetBoolean();
        }
        if (undoWorn && showNow) return HarnessResponse.Error(400, "invalid-field", "give undoWorn or showWornNow, not both");
        if (enabled == null && !undoWorn && !showNow)
            return HarnessResponse.Error(400, "invalid-field", "give enabled, undoWorn or showWornNow");

        if (undoWorn || showNow)
        {
            var started = await OnFramework(() =>
            {
                if (Game.AutoRefit().Busy || Game.VariantRepointBlocked()) return false;
                if (enabled is { } on) Game.SetShowAccessories(on);
                return Game.StartShowAccessoriesRun(undoWorn, decline);
            });
            return started
                ? HarnessResponse.Json(202, new { started = true })
                : HarnessResponse.Error(409, "busy", "the Gear variants walk (show accessories), the shader upgrade or auto refit is working; wait for /state showAccessories.busy == false");
        }
        var now = await OnFramework(() => Game.SetShowAccessories(enabled!.Value));
        return HarnessResponse.Json(200, new { enabled = now });
    }

    private async Task<HarnessResponse> Log(HarnessRequest request)
    {
        long? since = null;
        int max = LogRing.DefaultMax;
        if (request.Query.TryGetValue("since", out var sinceText))
        {
            if (!long.TryParse(sinceText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var s))
                return HarnessResponse.Error(400, "invalid-field", "since must be a non-negative integer");
            since = s;
        }
        if (request.Query.TryGetValue("max", out var maxText))
        {
            if (!int.TryParse(maxText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out max) || max < 1)
                return HarnessResponse.Error(400, "invalid-field", "max must be a positive integer");
        }
        var (collections, character) = await OnFramework(Game.NamesNow);
        names.AddAll(collections, character);
        var page = ring.Read(since, Math.Min(max, LogRing.MaxMax));
        return HarnessResponse.Json(200, new
        {
            session = jobs.Session, next = page.Next, oldest = page.Oldest, dropped = page.Dropped,
            lines = page.Lines.Select(l => new { seq = l.Seq, text = l.Text }),
        });
    }

    private async Task<HarnessResponse> Screenshot(HarnessRequest request)
    {
        bool ui = true;
        if (request.Query.TryGetValue("ui", out var uiText))
        {
            if (uiText == "true") ui = true;
            else if (uiText == "false") ui = false;
            else return HarnessResponse.Error(400, "invalid-field", "ui must be true or false");
        }
        uint viewport = await OnFramework(Game.ViewportId);
        try
        {
            var frame = await capture.Run(ct => Game.CaptureRaw(viewport, ui, ct));
            return new HarnessResponse(200, "image/png", FramePng.Encode(frame));
        }
        catch (CaptureBusyException) { return HarnessResponse.Error(429, "busy", "a screenshot is already being taken"); }
        catch (CaptureTimeoutException) { return HarnessResponse.Error(503, "capture-timeout", "the screenshot did not complete (is the game minimised?)"); }
        catch (BadFrameException e) { return HarnessResponse.Error(503, "capture-bad-frame", e.Message); }
        catch (Exception e) { return HarnessResponse.Error(503, "capture-failed", LogAnonymizer.Scrub($"{e.GetType().Name}: {e.Message}")); }
    }

    /// <summary>The body as a JSON object with only the allowed fields, or the error to answer with.</summary>
    private static (JsonElement Body, HarnessResponse? Error) JsonBody(HarnessRequest request, params string[] allowed)
    {
        var type = request.Header("Content-Type");
        if (type == null || !type.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase))
            return (default, HarnessResponse.Error(415, "unsupported-media-type", "send Content-Type: application/json"));
        JsonElement body;
        try
        {
            using var doc = JsonDocument.Parse(request.Body, new JsonDocumentOptions { AllowDuplicateProperties = false });
            body = doc.RootElement.Clone();
        }
        catch (JsonException) { return (default, HarnessResponse.Error(400, "bad-json", "the body is not valid JSON or repeats a field")); }
        if (!StringsDecode(body)) return (default, HarnessResponse.Error(400, "bad-json", "the body has text that is not valid UTF-8"));
        if (body.ValueKind != JsonValueKind.Object) return (default, HarnessResponse.Error(400, "bad-json", "the body must be a JSON object"));
        foreach (var p in body.EnumerateObject())
            if (!allowed.Contains(p.Name, StringComparer.Ordinal))
                return (default, HarnessResponse.Error(400, "invalid-field", $"unknown field {p.Name}"));
        return (body, null);
    }

    /// <summary>Every string in the body decodes: invalid UTF-8 or a lone surrogate escape parses, then throws on read.</summary>
    private static bool StringsDecode(JsonElement e)
    {
        try
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: _ = e.GetString(); return true;
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                    {
                        _ = p.Name;
                        if (!StringsDecode(p.Value)) return false;
                    }
                    return true;
                case JsonValueKind.Array:
                    foreach (var item in e.EnumerateArray()) if (!StringsDecode(item)) return false;
                    return true;
                default: return true;
            }
        }
        catch (InvalidOperationException) { return false; }
    }

    private static string? OptionalString(JsonElement body, string name, out HarnessResponse? error)
    {
        error = null;
        if (!body.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String || v.GetString() is not { Length: > 0 } s)
        {
            error = HarnessResponse.Error(400, "invalid-field", $"{name} must be a non-empty string");
            return null;
        }
        return s;
    }

    /// <summary>
    /// The body keys, as the size set's table names them, in the order asked: each through
    /// <see cref="SizeSetBatch.ParseKeys"/>, with <c>@women</c> allowed only on a men's body and <c>@men</c> only on a
    /// women's (<see cref="SizeSetKey"/>).
    /// </summary>
    internal static (List<string>? Keys, string? Error) ParseBodies(JsonElement bodies)
    {
        if (bodies.ValueKind != JsonValueKind.Array || bodies.GetArrayLength() == 0)
            return (null, "bodies must be a non-empty array of body keys");
        var keys = new List<string>();
        foreach (var item in bodies.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } raw)
                return (null, "every body must be a non-empty string");
            string lower = raw.ToLowerInvariant();
            string suffix = new[] { SizeSetKey.ForMenSuffix, SizeSetKey.ForWomenSuffix }
                .FirstOrDefault(s => lower.EndsWith(s, StringComparison.Ordinal)) ?? "";
            string baseKey = raw[..^suffix.Length];
            if (baseKey.Equals("all", StringComparison.OrdinalIgnoreCase) || baseKey.Contains(','))
                return (null, $"'{raw}' is not one body key");
            var parsed = SizeSetBatch.ParseKeys(baseKey, out var error);
            if (parsed is not [var key]) return (null, error ?? $"'{raw}' is not one body key");
            string full = key + suffix;
            if (suffix.Length > 0 && !(SizeSetKey.Parse(full) is { Kind: not SizeSetKeyKind.Own, IsKnown: true }))
                return (null, $"'{raw}': {suffix} is only for a known {(suffix == SizeSetKey.ForMenSuffix ? "men's" : "women's")} body");
            if (!keys.Contains(full)) keys.Add(full);
        }
        return (keys, null);
    }

    /// <summary>The framework hop every action shares: auto refit quiet, Penumbra there, the folder Penumbra's.</summary>
    private (string? ModDir, ModList? Mods, HarnessResponse? Error) CheckOnFramework(string mod)
    {
        if (Game.AutoRefit().Busy)
            return (null, null, HarnessResponse.Error(409, "auto-refit-busy", "auto refit is working; wait for /state autoRefit.busy == false"));
        return FindModOnFramework(mod);
    }

    /// <summary><see cref="FindMod"/> answered as a response: the lookup refit, restore and hair port share.</summary>
    private (string? ModDir, ModList? Mods, HarnessResponse? Error) FindModOnFramework(string mod)
    {
        var (dir, mods, error) = FindMod(mod);
        if (error != null) return (null, null, Answer(error));
        return (dir, mods, null);
    }

    private async Task<HarnessResponse> Refit(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "mod", "bodies", "remake", "keepHiddenSkin", "pubes", "ends", "madeOn", "madeOnSize");
        if (bad != null) return bad;
        string? mod = OptionalString(body, "mod", out bad);
        if (bad != null) return bad;
        if (mod == null) return HarnessResponse.Error(400, "invalid-field", "mod is required");
        if (!body.TryGetProperty("bodies", out var bodies)) return HarnessResponse.Error(400, "invalid-field", "bodies is required");
        var (keys, keyError) = ParseBodies(bodies);
        if (keys == null) return HarnessResponse.Error(400, "invalid-field", keyError!);
        bool remake = false;
        if (body.TryGetProperty("remake", out var remakeValue))
        {
            if (remakeValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "remake must be true or false");
            remake = remakeValue.GetBoolean();
        }
        // Optional: this run alone, never saved; absent runs with the Studio's saved choice.
        bool? keepHiddenSkin = null;
        if (body.TryGetProperty("keepHiddenSkin", out var keepValue))
        {
            if (keepValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "keepHiddenSkin must be true or false");
            keepHiddenSkin = keepValue.GetBoolean();
        }
        bool? pubes = null;
        if (body.TryGetProperty("pubes", out var pubesValue))
        {
            if (pubesValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "pubes must be true or false");
            pubes = pubesValue.GetBoolean();
        }
        bool? ends = null;
        if (body.TryGetProperty("ends", out var endsValue))
        {
            if (endsValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "ends must be true or false");
            ends = endsValue.GetBoolean();
        }
        string? madeOn = OptionalString(body, "madeOn", out bad);
        if (bad != null) return bad;
        string? madeOnSize = OptionalString(body, "madeOnSize", out bad);
        if (bad != null) return bad;
        if (madeOnSize != null && madeOn == null)
            return HarnessResponse.Error(400, "invalid-field", "madeOnSize needs madeOn");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (dir, mods, error) = await OnFramework(() => CheckOnFramework(mod));
            if (error != null) return error;
            if (HairBusy("refit", Path.Combine(mods!.ModsRoot, dir!)) is { } hairBusy) return hairBusy;
            var job = new HarnessJob(HarnessJobs.NewJobId(), "refit", dir!);
            var args = new RefitJob.Args(dir!, Path.Combine(mods!.ModsRoot, dir!), keys, remake, mods, keepHiddenSkin, pubes,
                                         ends, madeOn, madeOnSize);
            _ = jobs.Start(job, j => RefitJob.Run(jobs, j, args));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, modDir = dir, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    private async Task<HarnessResponse> Restore(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "job", "mod", "backup");
        if (bad != null) return bad;
        string? jobId = OptionalString(body, "job", out bad);
        if (bad != null) return bad;
        string? mod = OptionalString(body, "mod", out bad);
        if (bad != null) return bad;
        string? backupId = OptionalString(body, "backup", out bad);
        if (bad != null) return bad;
        if (jobId != null && (mod != null || backupId != null))
            return HarnessResponse.Error(400, "invalid-field", "give job alone, or mod (with an optional backup)");
        if (jobId == null && mod == null) return HarnessResponse.Error(400, "invalid-field", "give job, or mod");
        if (mod != null && string.Equals(mod, Game.ManagedModDir, StringComparison.OrdinalIgnoreCase))
            return HarnessResponse.Error(400, "managed-mod", "Proteus's own output mod is never refitted, hair-ported, restored or held");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var selected = RestoreJob.Select(jobs, jobId, mod, backupId);
            if (selected.Error != null) return selected.Error;
            var selection = selected.Selection!;
            var (dir, mods, error) = await OnFramework(() => CheckOnFramework(selection.Backup.ModDir));
            if (error != null) return error;
            string modRoot = Path.Combine(mods!.ModsRoot, dir!);
            if (HairBusy("restore", modRoot) is { } hairBusy) return hairBusy;
            var job = new HarnessJob(HarnessJobs.NewJobId(), "restore", dir!);
            _ = jobs.Start(job, j => RestoreJob.Run(jobs, j, selection, modRoot));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, modDir = dir, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>
    /// Install a local .pmp through Penumbra's own importer (see <see cref="InstallModJob"/>): the request is checked, the
    /// mod list snapshotted and the install asked for on the framework thread; the job then waits for the new folder.
    /// </summary>
    private async Task<HarnessResponse> InstallModAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "pmp");
        if (bad != null) return bad;
        string? pmp = OptionalString(body, "pmp", out bad);
        if (bad != null) return bad;
        // A local drive path only: a network share (UNC, //host/share) is never reached for.
        if (pmp == null || !Path.IsPathFullyQualified(pmp) || !pmp.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase)
            || pmp.StartsWith(@"\\", StringComparison.Ordinal) || pmp.StartsWith("//", StringComparison.Ordinal)
            || pmp.StartsWith(@"\/", StringComparison.Ordinal) || pmp.StartsWith(@"/\", StringComparison.Ordinal))
            return HarnessResponse.Error(400, "invalid-field", "pmp must be an absolute local path to a .pmp file");
        if (!File.Exists(pmp)) return HarnessResponse.Error(404, "not-found", "no such .pmp file");
        // The name the package gives itself, read only: an install of it already listed is reused, never doubled, and the
        // folder that appears must carry it.
        if (InstallModJob.PackName(pmp) is not { } name || string.IsNullOrWhiteSpace(name))
            return HarnessResponse.Error(400, "invalid-field", "the .pmp has no meta.json Name");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (before, existing, code) = await OnFramework(() =>
            {
                if (Game.Mods() is not { } mods) return ((IReadOnlySet<string>?)null, (string?)null, Penumbra.Api.Enums.PenumbraApiEc.SystemDisposed);
                if (mods.Mods.FirstOrDefault(m => string.Equals(m.Value, name, StringComparison.Ordinal)).Key is { } have)
                    return (null, have, Penumbra.Api.Enums.PenumbraApiEc.NothingChanged);
                var snapshot = new HashSet<string>(mods.Mods.Keys, StringComparer.OrdinalIgnoreCase);
                return (snapshot, null, Game.InstallMod(pmp));
            });
            if (existing != null)
                return HarnessResponse.Json(409, new { error = new { code = "exists", message = $"Penumbra already lists \"{name}\"; nothing installed" }, modDir = existing });
            if (before == null) return HarnessResponse.Error(503, "penumbra-unavailable", "Penumbra is not available");
            log.Information("[Proteus] harness: install-mod asked Penumbra to install \"{0}\": {1}", name, code);
            if (code != Penumbra.Api.Enums.PenumbraApiEc.Success)
                return HarnessResponse.Error(500, "install-failed", $"Penumbra answered {code} to the install");
            // No folder yet: the job names it once Penumbra lists it.
            var job = new HarnessJob(HarnessJobs.NewJobId(), "install-mod", "");
            _ = jobs.Start(job, j => InstallModJob.Run(jobs, j, new InstallModJob.Args(pmp, before, name)));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    private HarnessResponse Job(string id)
        => jobs.Find(id) is { } job ? Scrubbed(200, job.View()) : HarnessResponse.Error(404, "job-not-found", $"no job {id}");
}
