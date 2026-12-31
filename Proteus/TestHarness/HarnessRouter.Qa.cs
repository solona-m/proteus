using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Proteus.Services;

namespace Proteus.TestHarness;

/// <summary>
/// The routes that let QA check Proteus's idle disk I/O in game (ADR 0002, 2026-11-07 amendment): re-arm the boot probe,
/// save a colour edit through Proteus's own sidecar save, and switch auto refit for the session. Bodies are checked off the
/// framework thread; game reads run in one framework hop; file work runs on the request's worker, under
/// <see cref="HarnessSidecar"/>'s lock, with no framework hop inside it.
/// </summary>
internal sealed partial class HarnessRouter
{
    private async Task<HarnessResponse> BootRearm(HarnessRequest request)
    {
        var (_, bad) = JsonBody(request);
        if (bad != null) return bad;
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");
        var boot = await OnFramework(() =>
        {
            Game.RearmBoot();
            return Game.Boot();
        });
        return HarnessResponse.Json(200, new { rearmed = true, boot = BootBlock(boot) });
    }

    private static object BootBlock((bool Latched, int Step, long NextDueInMs) b)
        => new { latched = b.Latched, step = b.Step, nextDueInMs = b.NextDueInMs };

    /// <summary>The colour rows a request names: an option's, or the top level's with neither group nor option.</summary>
    internal static List<ColorTableRowPreset>? RowsOf(ProteusMetadata meta, string? group, string? option)
    {
        if (group == null) return meta.ColorTableRows;
        var g = meta.OptionGroups?.FirstOrDefault(x => string.Equals(x.PenumbraGroupName, group, StringComparison.OrdinalIgnoreCase));
        var o = g?.Options.FirstOrDefault(x => string.Equals(x.Name, option, StringComparison.OrdinalIgnoreCase));
        return o?.ColorTableRows;
    }

    private static string? DiffuseOf(ColorTableRowPreset row, bool subB) => (subB ? row.SubRowB : row.SubRowA)?.Diffuse;

    private static string? MatcapOf(ColorTableRowPreset? row, bool subB) => (subB ? row?.SubRowB : row?.SubRowA)?.Matcap;

    /// <summary>The (row, sub) holding a matcap in <paramref name="rows"/>, as "3A", or null.</summary>
    private static string? MatcapAt(List<ColorTableRowPreset>? rows)
        => Services.Matcap.ShellMatcap.Pick(rows) is { } p ? $"{p.Row}{p.Sub}" : null;

    private async Task<HarnessResponse> SidecarEdit(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "mod", "group", "option", "row", "sub", "diffuse", "matcap", "restoreMtime");
        if (bad != null) return bad;
        string? mod = OptionalString(body, "mod", out bad);
        if (bad != null) return bad;
        string? group = OptionalString(body, "group", out bad);
        if (bad != null) return bad;
        string? option = OptionalString(body, "option", out bad);
        if (bad != null) return bad;
        string? sub = OptionalString(body, "sub", out bad);
        if (bad != null) return bad;
        string? diffuse = OptionalString(body, "diffuse", out bad);
        if (bad != null) return bad;
        // A row matcap (plan overlay-row-matcap): a bare image name sets it (and clears any other sub-row's, D11), null
        // clears it. Given or not is told apart from null by the property itself.
        bool hasMatcap = body.TryGetProperty("matcap", out var matcapEl);
        string? matcap = null;
        if (hasMatcap)
        {
            // "" clears, as null does (the contract's form; null kept for convenience).
            if (matcapEl.ValueKind == JsonValueKind.String) matcap = matcapEl.GetString() is { Length: > 0 } m0 ? m0 : null;
            else if (matcapEl.ValueKind != JsonValueKind.Null)
                return HarnessResponse.Error(400, "invalid-field", "matcap must be an image name, \"\" or null");
            if (matcap != null && !Services.Matcap.ShellMatcap.ValidName(matcap))
                return HarnessResponse.Error(400, "invalid-field", "matcap must be a plain .png, .dds or .tex file name");
        }
        if (mod == null) return HarnessResponse.Error(400, "invalid-field", "mod is required");
        if (!ModBackup.SafeModDir(mod)) return HarnessResponse.Error(400, "invalid-field", "the mod folder name is not a plain folder name");
        if ((group == null) != (option == null)) return HarnessResponse.Error(400, "invalid-field", "group and option go together");
        if (!body.TryGetProperty("row", out var rowEl) || !WholeNumber(rowEl, 0, 1023, out var rowNo))
            return HarnessResponse.Error(400, "invalid-field", "row must be a whole number from 0 to 1023");
        if (sub is not (null or "A" or "B")) return HarnessResponse.Error(400, "invalid-field", "sub must be \"A\" or \"B\"");
        // A colour table has sixteen row pairs; a matcap anywhere else would be saved and never drawn.
        if (hasMatcap && rowNo is < 1 or > 16)
            return HarnessResponse.Error(400, "invalid-field", "a matcap goes on a row from 1 to 16");
        bool subB = sub == "B";
        if (diffuse == null && !hasMatcap)
            return HarnessResponse.Error(400, "invalid-field", "give diffuse, matcap or both");
        if (diffuse != null && !HexColour.IsMatch(diffuse))
            return HarnessResponse.Error(400, "invalid-field", "diffuse must be a colour like \"#RRGGBB\"");
        bool restoreMtime = false;
        if (body.TryGetProperty("restoreMtime", out var rm))
        {
            if (rm.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "restoreMtime must be true or false");
            restoreMtime = rm.GetBoolean();
        }

        // One hop: the gate, the folder, the entry as discovery sees it, the row. No file work.
        var found = await OnFramework(() =>
        {
            if (changes.Gate(jobs.Busy, Game.AutoRefit().Busy) is { } refused) return (null, null, refused);
            var (dir, _, error) = FindMod(mod);
            if (error != null) return (null, null, error);
            if (Game.DiscoverEntry(dir!) is not { } entry)
                return ((string?)null, (OverlayEntry?)null, ChangeResult.Fail(404, "not-a-proteus-mod", $"{dir} has no Proteus sidecar"));
            // A matcap may go on a row the author never coloured (the art's row exists without a preset); a colour needs one.
            var rowsThere = RowsOf(entry.Metadata, group, option);
            if (rowsThere == null || (diffuse != null && rowsThere.FirstOrDefault(r => r.Row == (int)rowNo) is null))
                return (null, null, ChangeResult.Fail(404, "row-not-found", $"{dir} has no colour row {rowNo} there"));
            return (dir, entry, (ChangeResult?)null);
        });
        if (found.Item3 is { } failed) return Answer(failed);
        string dir = found.Item1!;
        var entry = found.Item2!;
        var allRows = RowsOf(entry.Metadata, group, option)!;
        var row = allRows.FirstOrDefault(r => r.Row == (int)rowNo);
        string? before = row is null ? null : DiffuseOf(row, subB);
        string? matcapBefore = MatcapAt(allRows);
        (int Row, bool IsA)? moved = null;
        string metaPath = Path.Combine(entry.SidecarRoot, SidecarDiscoveryService.MetadataFile);

        // Under the sidecar lock: back up, save through Proteus's own save, record. No framework hop in here.
        SidecarStamp? stampBefore = null, stampAfter = null;
        bool mtimeRestored = false, stagedSince = false;
        var edit = changes.Sidecar.Edit(dir, metaPath, () => Game.HasStaged(dir), () =>
        {
            stampBefore = SidecarCache.StatFile(metaPath);
            if (diffuse != null)
            {
                var target = subB ? (row!.SubRowB ??= new ColorTableSubRowPreset()) : (row!.SubRowA ??= new ColorTableSubRowPreset());
                target.Diffuse = diffuse;
            }
            // The editor's own rule: one matcap per overlay, a cell left blank dropped.
            if (hasMatcap) moved = Gui.ShellMatcapPickerModel.Apply(allRows, (int)rowNo, !subB, matcap);
            // Narrows (cannot close) the window in which a user's edit staged since the check would be flushed first and
            // then saved over; see the QA guide.
            if (Game.HasStaged(dir)) { stagedSince = true; return false; }
            if (!Game.SaveSidecar(entry)) return false;
            if (restoreMtime && stampBefore is { } sb)
            {
                File.SetLastWriteTimeUtc(metaPath, new DateTime(sb.LastWriteTicksUtc, DateTimeKind.Utc));
                mtimeRestored = true;
            }
            stampAfter = SidecarCache.StatFile(metaPath);
            return true;
        }, backup => backup!);
        if (stagedSince)
            return HarnessResponse.Error(409, "user-edit-held", $"{dir} gained a colour edit that is not saved yet; nothing was saved");
        if (edit.Status != 200) return Answer(edit);

        // After the lock: read it back through discovery (its cache), then recomposite. A mod the active design binding
        // governs composites from the binding's colours, so the saved colour cannot show there: say so.
        var (readBack, readBackMatcap, governed) = await OnFramework(() =>
        {
            var again = Game.DiscoverEntry(dir);
            var r = again is null ? null : RowsOf(again.Metadata, group, option)?.FirstOrDefault(x => x.Row == (int)rowNo);
            Game.Recomposite("test harness: sidecar edit");
            return (r is null ? null : DiffuseOf(r, subB), MatcapOf(r, subB), Game.EditState(dir).Governed);
        });
        return Scrubbed(200, new
        {
            mode = "save", mod = dir, before, after = diffuse, readBack,
            matcapBefore, matcapAfter = hasMatcap ? matcap : null, readBackMatcap,
            moved = moved is { } m ? $"{m.Row}{(m.IsA ? "A" : "B")}" : null,
            stampBefore = StampJson(stampBefore), stampAfter = StampJson(stampAfter),
            sameLength = stampBefore is { } b0 && stampAfter is { } a0 && b0.Length == a0.Length,
            mtimeRestored, backup = edit.Body, recomposite = true, governed,
        });
    }

    private static object? StampJson(SidecarStamp? s) => s is { } v ? new { length = v.Length, ticks = v.LastWriteTicksUtc } : null;

    private async Task<HarnessResponse> SidecarView(HarnessRequest request)
    {
        if (!request.Query.TryGetValue("mod", out var mod) || mod is not { Length: > 0 })
            return HarnessResponse.Error(400, "invalid-field", "mod is required");
        request.Query.TryGetValue("group", out var group);
        request.Query.TryGetValue("option", out var option);
        if (string.IsNullOrEmpty(group) != string.IsNullOrEmpty(option))
            return HarnessResponse.Error(400, "invalid-field", "group and option go together");
        int? rowFilter = null;
        if (request.Query.TryGetValue("row", out var rowText) && rowText is { Length: > 0 })
        {
            if (!int.TryParse(rowText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var r))
                return HarnessResponse.Error(400, "invalid-field", "row must be a whole number");
            rowFilter = r;
        }
        string? g = string.IsNullOrEmpty(group) ? null : group, o = string.IsNullOrEmpty(option) ? null : option;

        var result = await OnFramework(() =>
        {
            var (dir, _, error) = FindMod(mod);
            if (error != null) return ((object?)null, error);
            if (Game.DiscoverEntry(dir!) is not { } entry)
                return (null, ChangeResult.Fail(404, "not-a-proteus-mod", $"{dir} has no Proteus sidecar"));
            var rows = RowsOf(entry.Metadata, g, o);
            object view = new
            {
                mod = dir, found = rows != null,
                rows = (rows ?? []).Where(r => rowFilter == null || r.Row == rowFilter)
                                   .Select(r => new { row = r.Row, diffuseA = r.SubRowA?.Diffuse, diffuseB = r.SubRowB?.Diffuse,
                                                      matcapA = r.SubRowA?.Matcap, matcapB = r.SubRowB?.Matcap }),
                staged = Game.HasStaged(dir!),
            };
            return (view, (ChangeResult?)null);
        });
        return result.Item2 is { } failed ? Answer(failed) : Scrubbed(200, result.Item1);
    }

    private async Task<HarnessResponse> AutoRefitAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "enabled", "refitWornNow", "refitWornUndo", "mod", "slot", "pubes");
        if (bad != null) return bad;
        if (body.TryGetProperty("slot", out _) && !body.TryGetProperty("refitWornUndo", out _))
            return HarnessResponse.Error(400, "invalid-field", "slot goes with refitWornUndo");
        if (body.TryGetProperty("refitWornUndo", out var undo))
        {
            if (undo.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "refitWornUndo must be true");
            if (body.TryGetProperty("refitWornNow", out _) || body.TryGetProperty("enabled", out _) || body.TryGetProperty("pubes", out _))
                return HarnessResponse.Error(400, "invalid-field", "give refitWornUndo alone with mod");
            string? undoMod = OptionalString(body, "mod", out bad);
            if (bad != null) return bad;
            if (undoMod == null) return HarnessResponse.Error(400, "invalid-field", "mod is required with refitWornUndo");
            string? slot = OptionalString(body, "slot", out bad);
            if (bad != null) return bad;
            if (slot != null && !AutoRefitDecisions.WornSlots.Contains(slot))
                return HarnessResponse.Error(400, "invalid-field", "slot must be one of " + string.Join(", ", AutoRefitDecisions.WornSlots));
            return await RefitWornUndo(undoMod, slot);
        }
        if (body.TryGetProperty("refitWornNow", out var now))
        {
            if (now.ValueKind != JsonValueKind.True) return HarnessResponse.Error(400, "invalid-field", "refitWornNow must be true");
            if (body.TryGetProperty("enabled", out _) || body.TryGetProperty("pubes", out _))
                return HarnessResponse.Error(400, "invalid-field", "give enabled/pubes or refitWornNow, not both");
            string? mod = OptionalString(body, "mod", out bad);
            if (bad != null) return bad;
            if (mod == null) return HarnessResponse.Error(400, "invalid-field", "mod is required with refitWornNow");
            return await RefitWornNow(mod);
        }
        if (body.TryGetProperty("mod", out _)) return HarnessResponse.Error(400, "invalid-field", "mod goes with refitWornNow or refitWornUndo");
        bool hasEnabled = body.TryGetProperty("enabled", out var e), hasPubes = body.TryGetProperty("pubes", out var p);
        if (!hasEnabled && !hasPubes)
            return HarnessResponse.Error(400, "invalid-field", "enabled or pubes is required: true or false");
        if (hasEnabled && e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return HarnessResponse.Error(400, "invalid-field", "enabled must be true or false");
        if (hasPubes && p.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return HarnessResponse.Error(400, "invalid-field", "pubes must be true or false");
        bool? enabled = hasEnabled ? e.GetBoolean() : null;
        bool? pubes = hasPubes ? p.GetBoolean() : null;
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");
        if (jobs.Busy) return HarnessResponse.Error(409, "busy", "a harness job is running");

        var answer = await OnFramework(() =>
        {
            var before = Game.AutoRefitEnabled();
            bool? beforeEnabled = null;
            if (enabled is { } on)
            {
                Game.SetAutoRefitOverride(on);
                beforeEnabled = changes.NoteAutoRefitOverride(on, before.Effective).BeforeEffective;
            }
            if (pubes is { } keep)
            {
                var pubesBefore = Game.AutoRefitPubes();
                Game.SetAutoRefitPubesOverride(keep);
                changes.NoteAutoRefitPubesOverride(keep, pubesBefore.Effective);
            }
            var now = Game.AutoRefitEnabled();
            var nowPubes = Game.AutoRefitPubes();
            return new
            {
                config = now.Config, harnessOverride = now.Override, effective = now.Effective,
                before = beforeEnabled ?? changes.AutoRefitBeforeEffective ?? before.Effective,
                pubes = new { config = nowPubes.Config, harnessOverride = nowPubes.Override, effective = nowPubes.Effective },
            };
        });
        return HarnessResponse.Json(200, answer);
    }

    /// <summary>
    /// "Refit what I'm wearing now" for one worn mod (see <see cref="AutoRefitNowJob"/>). Refused unless auto refit can
    /// run now, so nothing is ever left waiting to run; the mod's collection setting and the collection's auto refit
    /// preference are recorded before the job exists (503 record-failed otherwise), the mod backed up by the job.
    /// </summary>
    private async Task<HarnessResponse> RefitWornNow(string mod)
    {
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");
        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (job, args, error) = await OnFramework<(HarnessJob?, AutoRefitNowJob.Args?, HarnessResponse?)>(() =>
            {
                var (dir, mods, found) = FindMod(mod);
                if (found != null) return (null, null, Answer(found));
                if (Game.AutoRefit().Busy)
                    return (null, null, HarnessResponse.Error(409, "auto-refit-busy", "auto refit is working; wait for /state autoRefit.busy == false"));
                if (!Game.CanRunAutoRefitNow())
                    return (null, null, HarnessResponse.Error(409, "auto-refit-off", "auto refit is off, or the character's collection has no preferred body"));
                string modRoot = System.IO.Path.Combine(mods!.ModsRoot, dir!);
                if (!Game.IsWornFrom(modRoot))
                    return (null, null, HarnessResponse.Error(400, "mod-not-worn", $"nothing the character wears is drawn from '{dir}'"));
                if (Game.PlayerCollection() is not { } coll)
                    return (null, null, HarnessResponse.Error(409, "no-collection", "the character has no Penumbra collection"));
                if (changes.Bindings.BeginExternalPermanent(coll, dir!, out var before) is { } refused)
                    return (null, null, Answer(refused));
                var j = new HarnessJob(HarnessJobs.NewJobId(), "auto-refit-now", dir!);
                if (!changes.AutoRefitPreference.Begin(coll, j.Id))
                    return (null, null, HarnessResponse.Error(503, "record-failed", "the auto refit preference could not be recorded; nothing was started"));
                return (j, new AutoRefitNowJob.Args(dir!, modRoot, coll, before, changes), null);
            });
            if (error != null) return error;
            _ = jobs.Start(job!, x => AutoRefitNowJob.Run(jobs, x, args!));
            started = true;
            return HarnessResponse.Json(202, new { job = job!.Id, mod = job.ModDir, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>
    /// Auto refit's "Undo for what I'm wearing" for one worn mod (see <see cref="AutoRefitUndoJob"/>, #122). Refused unless
    /// auto refit is quiet; refused for a mod Proteus made (409 proteus-made-mod: the undo would delete it, which this route
    /// never does). The mod's collection setting and the auto refit preference are recorded before the job exists; the
    /// mod is backed up whole by the job.
    /// </summary>
    private async Task<HarnessResponse> RefitWornUndo(string mod, string? slot)
    {
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");
        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (job, args, error) = await OnFramework<(HarnessJob?, AutoRefitUndoJob.Args?, HarnessResponse?)>(() =>
            {
                var (dir, mods, found) = FindMod(mod);
                if (found != null) return (null, null, Answer(found));
                string modRoot = System.IO.Path.Combine(mods!.ModsRoot, dir!);
                if (Game.IsMadeByProteus(modRoot))
                    return (null, null, HarnessResponse.Error(409, "proteus-made-mod", $"'{dir}' is a mod Proteus made; undoing could delete it, which this route never does"));
                if (Game.AutoRefit().Busy)
                    return (null, null, HarnessResponse.Error(409, "auto-refit-busy", "auto refit is working; wait for /state autoRefit.busy == false"));
                if (!Game.IsWornFrom(modRoot))
                    return (null, null, HarnessResponse.Error(400, "mod-not-worn", $"nothing the character wears is drawn from '{dir}'"));
                if (Game.PlayerCollection() is not { } coll)
                    return (null, null, HarnessResponse.Error(409, "no-collection", "the character has no Penumbra collection"));
                if (changes.Bindings.BeginExternalPermanent(coll, dir!, out var before) is { } refused)
                    return (null, null, Answer(refused));
                var j = new HarnessJob(HarnessJobs.NewJobId(), "auto-refit-undo", dir!);
                if (!changes.AutoRefitPreference.Begin(coll, j.Id))
                    return (null, null, HarnessResponse.Error(503, "record-failed", "the auto refit preference could not be recorded; nothing was started"));
                return (j, new AutoRefitUndoJob.Args(dir!, modRoot, coll, before, changes, slot), null);
            });
            if (error != null) return error;
            _ = jobs.Start(job!, x => AutoRefitUndoJob.Run(jobs, x, args!));
            started = true;
            return HarnessResponse.Json(202, new { job = job!.Id, mod = job.ModDir, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>The <c>/state</c> blocks the idle disk I/O checks add.</summary>
    private sealed record QaStateView(object Boot, object? Collections, object AutoRefitEnabled, object BodyIndex, object? Io,
                                      object LeftoverSidecar);

    /// <summary>What <c>/state</c> adds for the idle disk I/O checks, read in the state's framework hop.</summary>
    private QaStateView QaState()
    {
        var bodyIndex = Game.BodyIndex();
        var enabled = Game.AutoRefitEnabled();
        var io = Game.Io();
        return new QaStateView(
            BootBlock(Game.Boot()),
            Game.Collections()?.Select(c => new { id = c.Id, player = c.Player }).ToList(),
            new { config = enabled.Config, harnessOverride = enabled.Override, effective = enabled.Effective },
            new { built = bodyIndex.Built, stale = bodyIndex.Stale, refreshing = bodyIndex.Refreshing, generation = bodyIndex.Generation },
            io is { } v ? new { windowAgeMs = v.WindowAgeMs, counts = v.Counts } : null,
            changes.LeftoverSidecars.Select(l => new { session = l.Session, mod = l.Mod, backup = l.Backup,
                                                       fileMatchesHarnessWrite = l.FileMatchesHarnessWrite }).ToList());
    }
}
