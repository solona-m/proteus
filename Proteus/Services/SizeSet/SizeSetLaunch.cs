using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace Proteus.Services;

/// <summary>
/// Starting a size set on an installed mod: what the Studio's "Make every size" button does, shared so the QA test
/// harness (Proteus/TestHarness/, dev builds only) runs the identical code. Two halves, on the threads they need:
/// <see cref="Prepare"/> on the framework thread, with Penumbra's answers handed in; <see cref="Start"/> on a worker,
/// which posts the after-change however the run ends, once it wrote anything and the mod's meta.json is free (#173).
/// </summary>
internal static class SizeSetLaunch
{
    /// <summary>Bodies the ranking may keep cached between runs — as the automatic refit keeps them.</summary>
    internal const int CachedBodiesKept = 400;

    /// <summary>A request ready to run, with the Penumbra answers the worker needs.</summary>
    internal sealed record Prepared(SizeSetRefit.Request Request, IReadOnlyDictionary<string, string> Mods, string ModsRoot);

    /// <summary>What a run came to: the result the panel shows, the outcome of every size, and how long it took.</summary>
    internal sealed record Outcome(SizeSetRefit.Result Result, SizeSetRefit.RunLog RunLog, double Seconds);

    /// <summary>
    /// Where the brush's backups of a mod's remade models go: in the plugin's config folder, never in the mod, where a
    /// backup is never inert. Kept, not cleaned up: they are the only copy of what the brush was used on.
    /// </summary>
    internal static string RetiredBrushFolder(string configDir, string modRoot)
        => System.IO.Path.Combine(configDir, "retired-brush", System.IO.Path.GetFileName(modRoot.TrimEnd('\\', '/')));

    /// <summary>
    /// The request for a run. Framework thread: the game's own bodies are read here (a read that failed on the worker
    /// would leave the automatic refit without the game's body too), and the collection's skeletons are asked for once.
    /// </summary>
    /// <param name="mods">Penumbra's mod list (folder → name), asked for by the caller.</param>
    /// <param name="modsRoot">Penumbra's mod folder.</param>
    /// <param name="resolvePlayerPaths">Penumbra's resolve for the player's collection (IPC); null answers mean none.</param>
    /// <param name="retireBrushTo">Where a remade size's brush backup is kept: <see cref="RetiredBrushFolder"/>.</param>
    /// <param name="madeOnSize">The size of <paramref name="madeOn"/> chosen beside it; null for none, and without a body.</param>
    /// <param name="pubes">Bring each new body's pubes in with its skin: <see cref="Configuration.SizeSetPubes"/>.</param>
    internal static Prepared Prepare(IReadOnlyDictionary<string, string> mods, string modsRoot,
                                     Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string?>?> resolvePlayerPaths,
                                     string modRoot, IReadOnlyList<string> keys, bool yas, bool remake, bool ends,
                                     bool piercings, bool keepHiddenSkin, string? madeOn,
                                     string retireBrushTo, Func<string, byte[]?> readGameFile, IPluginLog log, bool pubes = false,
                                     string? madeOnSize = null)
    {
        var gameBodies = SizeSetRefit.GameBodies(keys, readGameFile, ends);
        // A women's mod's men's versions, and a men's piece made from the women's model beside it, are made for the men's
        // skeleton the player's collection gives (IVCS when installed), and a shared shoe's women's ones for the women's,
        // asked for here — IPC — once; the game's own when Penumbra gives nothing.
        SizeSetRefit.AcrossInputs? across = null;
        if (SizeSetRefit.NeedsAcross(keys, madeOn))
        {
            var skeletons = new[] { OtherRaceWearer.BaseSkeletonPath(CrossSexRefit.Men),
                                    OtherRaceWearer.BaseSkeletonPath(CrossSexRefit.Women) };
            var resolved = resolvePlayerPaths(skeletons);
            if (resolved == null) log.Information("[Proteus] size set: the collection's skeletons could not be asked for; the game's are used");
            across = new SizeSetRefit.AcrossInputs(path => resolved?.GetValueOrDefault(path));
        }
        var request = new SizeSetRefit.Request(modRoot, keys, yas, remake, [], readGameFile, ends,
                                               race => gameBodies.GetValueOrDefault(race), piercings, across, madeOn,
                                               KeepHiddenSkin: keepHiddenSkin, Pubes: pubes, MadeOnSize: madeOn != null ? madeOnSize : null,
                                               RetireBrushTo: retireBrushTo);
        return new Prepared(request, mods, modsRoot);
    }

    /// <summary>
    /// Run on a worker. However the run ends — done, failed or stopped mid-run — <paramref name="afterChange"/> is handed
    /// to <paramref name="postToFramework"/> as it ends, if the run wrote anything: a run that threw after its first save
    /// must still tell Penumbra, and one that wrote nothing must not. Nor is it told while another program holds the mod's
    /// meta.json: a reload that cannot read the manifest can drop the mod from Penumbra's list (#173).
    /// </summary>
    /// <param name="notReloaded">Told, on the worker and before the task completes, that files were written but Penumbra was
    /// not asked to reload the mod, and why. A cancelled or failed run has no outcome to carry the warning.</param>
    /// <param name="postToFramework">Puts the after-change on the framework thread. The Studio posts and forgets; the
    /// harness keeps the task to wait on it.</param>
    /// <param name="run">The run itself; <see cref="SizeSetRefit.Run(SizeSetRefit.Request, SizeSetRefit.RunLog, UVRemapService?, IPluginLog, Action{string}, CancellationToken)"/>
    /// unless a test stands in.</param>
    internal static Task<Outcome> Start(Prepared prepared, BodyModIndex index, UVRemapService? uvRemap, IPluginLog log,
                                        Action<string> progress, Action afterChange, Action<string> notReloaded,
                                        Action<Action> postToFramework, CancellationToken ct,
                                        Func<SizeSetRefit.Request, SizeSetRefit.RunLog, CancellationToken, int>? run = null)
    {
        run ??= (request, sizes, token) => SizeSetRefit.Run(request, sizes, uvRemap, log, progress, token);
        return Task.Run(() =>
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            // A run reads hundreds of megabytes of models: a blocking full collection partway would stop the game too.
            var latency = System.Runtime.GCSettings.LatencyMode;
            System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
            var runLog = new SizeSetRefit.RunLog();
            bool told = false;
            // Once: before the outcome is made on a run that finished, so its warnings carry it; else as the run unwinds.
            void TellPenumbra()
            {
                if (told) return;
                told = true;
                if (!runLog.Touched) return;
                try
                {
                    PenumbraModMeta.ThrowIfHeld(prepared.Request.ModRoot);
                }
                catch (PenumbraModMeta.ManifestInUseException e)
                {
                    log.Warning(e, "[Proteus] size set: {0} was changed but not reloaded in Penumbra", prepared.Request.ModRoot);
                    string warning = Localization.Strings.SizeSet.NotReloaded;
                    runLog.Warnings.Add(warning);
                    notReloaded(warning);
                    return;
                }
                Post(afterChange, postToFramework, log);
            }
            try
            {
                var bodies = index.RefreshState(prepared.Mods, prepared.ModsRoot).List;
                int made = run(prepared.Request with { Bodies = bodies }, runLog, ct);
                TellPenumbra();
                return new Outcome(SizeSetRefit.ResultOf(runLog, made), runLog, started.Elapsed.TotalSeconds);
            }
            finally
            {
                System.Runtime.GCSettings.LatencyMode = latency;
                BodySizeMatch.ForgetCandidatesBeyond(CachedBodiesKept);
                TellPenumbra();
            }
        }, ct);
    }

    /// <summary>Hand the after-change to the framework; a plugin unloading under a run has nothing left to tell.</summary>
    private static void Post(Action afterChange, Action<Action> postToFramework, IPluginLog log)
    {
        try { postToFramework(afterChange); }
        catch (Exception e) { log.Warning(e, "[Proteus] size set: could not reach the framework to reload the mod"); }
    }
}
