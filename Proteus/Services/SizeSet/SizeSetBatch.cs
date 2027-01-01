using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Dalamud.Plugin.Services;

namespace Proteus.Services;

/// <summary>
/// The size set run headlessly on an unpacked mod — <c>Proteus.Refit --size-set</c>, for a batch over many packs. It
/// builds the request the in-game panel builds (<see cref="Gui.SizeSetPanel"/>) from plain files: the bodies from the
/// folders under Penumbra's mod folder, the game's data from the game, the men's skeleton from the game or a file.
/// <para/>
/// The mod is a work copy outside that folder, and a v3 one is converted first (<see cref="PenumbraModMeta.MigrateWorkCopy"/>)
/// — only when it has pieces to size, so a mod with none is left exactly as it was. Every body mod is only read.
/// <para/>
/// One difference from the panel: in game, Penumbra's mod list includes the mod being sized, so a body mod could be its
/// own garments' source. Here the mod is never one of the bodies.
/// </summary>
internal static class SizeSetBatch
{
    /// <param name="ModRoot">The unpacked mod: a work copy, outside <paramref name="ModsRoot"/>.</param>
    /// <param name="ModsRoot">Penumbra's mod folder: where the bodies are found, by their files.</param>
    /// <param name="Keys">The women's and men's bodies asked for (<see cref="ParseKeys"/>).</param>
    /// <param name="Men">Men's versions of the women's pieces, and men's pieces onto the men's bodies.</param>
    /// <param name="Ends">Shoes and gloves too.</param>
    /// <param name="MensSkeleton">A men's base skeleton file the men's versions are made for; null for the game's own.</param>
    /// <param name="ModDirs">The folders under <paramref name="ModsRoot"/> to look for bodies in; null for all of them.
    /// For tests.</param>
    /// <param name="MadeOn">The body mod's folder under <paramref name="ModsRoot"/> the chest and legs were made on, for the
    /// sizes the automatic reading cannot place (<see cref="SizeSetRefit.Request.MadeOn"/>); null for none.</param>
    /// <param name="MadeOnSize">The size of <paramref name="MadeOn"/> a skinless chest, legs or shoe piece, or a glove-slot
    /// jacket, with no size in its
    /// option names was made on (<see cref="SizeSetRefit.Request.MadeOnSize"/>), checked by <see cref="MadeOnSize"/>; null
    /// for none. Unused without <paramref name="MadeOn"/>.</param>
    /// <param name="Remake">Make again the sizes the mod already has (<see cref="SizeSetRefit.Request.Remake"/>), as the
    /// Studio's "Remake" does; false skips them, and a mod with every size reports it.</param>
    /// <param name="Accessories">Size wrists garments too (<see cref="SizeSetRefit.Request.Accessories"/>).</param>
    /// <param name="LegsFrom">The legs body file a chest piece's hem was made on (<see cref="SizeSetRefit.Request.LegsFrom"/>);
    /// null to read it.</param>
    internal sealed record Inputs(string ModRoot, string ModsRoot, IReadOnlyList<string> Keys, bool Men, bool Ends,
                                  Func<string, byte[]?> ReadGameFile, UVRemapService? UvRemap, IPluginLog Log,
                                  string? MensSkeleton = null, IReadOnlyCollection<string>? ModDirs = null,
                                  string? MadeOn = null, string? MadeOnSize = null, bool Remake = false,
                                  bool Accessories = false, string? LegsFrom = null);

    /// <summary>A body file the run found for a key, by its folder; null when none is installed.</summary>
    internal sealed record BodyMod(string Key, string Slot, bool Yas, string? Folder);

    /// <summary>What a run did, beside its <see cref="SizeSetRefit.RunLog"/>.</summary>
    /// <param name="RefusalCode">Set when nothing ran: "manifest-in-use" (another program holds it), "manifest-unreadable",
    /// "version-too-old", "migration-failed" or "made-on-not-a-body"; or "unexpected", when the run stopped on an error.</param>
    /// <param name="MadeOn">The body mod's folder chosen as "Made on", or null.</param>
    /// <param name="MadeOnSize">The size given as --made-on-size, or null.</param>
    internal sealed record Outcome(IReadOnlyList<string> Keys, string? RefusalCode, string? Refusal,
                                   PenumbraModMeta.MigrationOutcome? Migrated, bool Cancelled,
                                   IReadOnlyList<BodyMod> BodyMods, IReadOnlyList<string> MissingBodies,
                                   double Seconds, double ScanSeconds, double MigrateSeconds, string? MadeOn = null,
                                   string? MadeOnSize = null);

    /// <summary>The women's bodies, by key, in the table's order: what "all" means.</summary>
    internal static IReadOnlyList<string> WomensKeys
        => SupportedBodies.Choices.Where(c => !c.Male).Select(c => c.Key).ToList();

    /// <summary>What a body key may be, for a usage error.</summary>
    private static string KeyForms
        => $"{string.Join(", ", SupportedBodies.Choices.Select(c => c.Key))}, all, "
         + "or mod:women:<folder> / mod:men:<folder> for an installed body mod without a size list of its own";

    /// <summary>
    /// The bodies asked for, in the order the size set runs them (<see cref="SupportedBodies.Ordered"/>): the table's keys
    /// in its order, then <c>mod:women:&lt;folder&gt;</c> and <c>mod:men:&lt;folder&gt;</c> by folder. Case, spaces and
    /// repeats do not matter; "all" is every known women's body. Null, with why, when a key is neither, a body key is
    /// malformed (an empty folder, a separator, "." or "..", "@women" or "@men" on a folder's), or none is given.
    /// </summary>
    internal static IReadOnlyList<string>? ParseKeys(string list, out string? error)
    {
        error = null;
        var asked = list.Split(',').Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length > 0).ToList();
        if (asked.Count == 0)
        {
            error = $"--bodies names no body; one or more of: {KeyForms}";
            return null;
        }
        if (asked.Contains("all")) asked = [.. asked.Where(k => k != "all"), .. WomensKeys];
        var keys = new List<string>();
        var unknown = new List<string>();
        foreach (string k in asked)
        {
            if (SupportedBodies.Choices.Any(c => c.Key == k)) keys.Add(k);
            else if (DerivedBodies.TryParse(k, out string race, out string folder) && !SizeSetKey.HasSuffix(folder))
                keys.Add(DerivedBodies.KeyOf(folder, race == "0101"));
            else unknown.Add(k);
        }
        if (unknown.Count > 0)
        {
            error = $"--bodies: no body called {string.Join(", ", unknown.Distinct())}; one or more of: {KeyForms}";
            return null;
        }
        return SupportedBodies.Ordered(keys);
    }

    /// <summary>
    /// The --made-on-size given, trimmed, when it is a named size of <paramref name="body"/> in any of its tables (chest
    /// and legs, plain and YAS, both races) by <see cref="SupportedBodies.SizeNamed"/>: "S", "small" and "Bibo S" are
    /// Bibo+'s S, "Rue S" is not. Null, with why naming the body's sizes, for any other — or when Proteus knows no named
    /// sizes of it.
    /// </summary>
    /// <param name="field">What the caller calls the size, for the error.</param>
    internal static string? MadeOnSize(string size, BodyModIndex.Entry body, out string? error, string field = "--made-on-size")
    {
        error = null;
        string given = size.Trim();
        var tables = new[] { "_top", "_dwn" }
                     .SelectMany(slot => new[] { "0201", "0101" }.SelectMany(race => new[] { false, true }
                         .Select(yas => SupportedBodies.MadeOnTable(body, slot, race, yas))))
                     .OfType<SupportedBodies.Body>()
                     .Where(t => t.Sizes.Any(s => s.Name.Length > 0))
                     .Distinct()
                     .ToList();
        if (tables.Count == 0)
        {
            error = $"{field} {given}: Proteus knows no named sizes of {body.Name}";
            return null;
        }
        if (tables.Any(t => SupportedBodies.SizeNamed(given, t) != null)) return given;
        var names = tables.SelectMany(t => t.Sizes).Select(s => s.Name).Where(n => n.Length > 0)
                          .Distinct(StringComparer.OrdinalIgnoreCase);
        error = $"{field} {given} is no size of {body.Name}; one of: {string.Join(", ", names)}";
        return null;
    }

    /// <summary>
    /// The "Made on" body as the run takes it: a folder name under <paramref name="modsRoot"/>, or a full path directly
    /// under it reduced to its name. Null, with why, for a path anywhere else or a folder that is not there.
    /// </summary>
    internal static string? MadeOnFolder(string madeOn, string modsRoot, out string? error)
    {
        error = null;
        string name = madeOn.TrimEnd('\\', '/');
        if (Path.IsPathRooted(name))
        {
            // Resolved first: "…\Bibo+\." or "…\x\..\Bibo+" name the folder they resolve to.
            string full = Path.GetFullPath(name).TrimEnd('\\', '/');
            string parent = Path.GetDirectoryName(full) ?? "";
            if (!string.Equals(parent.TrimEnd('\\', '/'), Path.GetFullPath(modsRoot).TrimEnd('\\', '/'),
                               StringComparison.OrdinalIgnoreCase))
            {
                error = $"--made-on {madeOn} is not a folder under --mods-root";
                return null;
            }
            name = Path.GetFileName(full);
        }
        // A name is one folder: never the mod folder itself, its parent, or a folder further down.
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['\\', '/']) >= 0
            || !Directory.Exists(Path.Combine(modsRoot, name)))
        {
            error = $"--made-on {madeOn}: no such folder under --mods-root";
            return null;
        }
        return name;
    }

    /// <summary>Why a run cannot start, or null. Nothing is read beyond what the check needs and nothing is written.</summary>
    internal static string? Validate(string modRoot, string modsRoot, string game, string? skeleton)
    {
        if (File.Exists(modRoot))
            return modRoot.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase) || modRoot.EndsWith(".ttmp2", StringComparison.OrdinalIgnoreCase)
                ? $"--size-set {modRoot} is a pack: unpack it first, into a work folder"
                : $"--size-set {modRoot} is a file, not a mod folder";
        if (!Directory.Exists(modRoot)) return $"--size-set {modRoot} does not exist";
        if (!File.Exists(Path.Combine(modRoot, PenumbraModMeta.MetaFile)))
            return $"--size-set {modRoot} has no {PenumbraModMeta.MetaFile}: not a mod folder";
        if (!Directory.Exists(modsRoot)) return $"--mods-root {modsRoot} does not exist";
        if (PenumbraModMeta.IsAtOrUnder(modRoot, modsRoot))
            return $"--size-set {modRoot} is inside --mods-root: size a work copy, never an installed mod";
        if (!Directory.Exists(Path.Combine(game, "ffxiv")))
            return $"--game {game} is not the game's sqpack folder (it has no ffxiv folder)";
        if (skeleton != null && !File.Exists(skeleton)) return $"--skeleton {skeleton} does not exist";
        return null;
    }

    /// <summary>The keys a run goes through for a mod of <paramref name="pieces"/>: what is offered for it, in the
    /// panel's order, of what was asked — and with <paramref name="men"/>, the men's bodies, for men's pieces and for the
    /// women's pieces' men's versions both.</summary>
    /// <param name="modRoot">The mod's folder: "for men" is offered for a women's piece whose author's men's model no file of
    /// reads as a model, too (see <see cref="SizeSetRefit.Offered"/>).</param>
    /// <param name="installed">The body mods found: a body without a table asked for is offered by the slots the pieces
    /// need when it is one of them, else by its key's race, so the run says it is missing. Only the asked ones are read.</param>
    internal static IReadOnlyList<string> RunKeys(IReadOnlyList<SizeSetRefit.Piece> pieces, IReadOnlyList<string> asked, bool men,
                                                  string? modRoot = null, IReadOnlyList<BodyModIndex.Entry>? installed = null)
    {
        var wanted = new HashSet<string>(asked, StringComparer.Ordinal);
        if (men)
            foreach (var (key, _, _) in SupportedBodies.Choices.Where(c => c.Male))
            {
                wanted.Add(key);
                wanted.Add(new SizeSetKey(key, SizeSetKeyKind.ForMen).ToString());
            }
        var bodies = AskedListed(asked, installed ?? []);
        // No game reader: "for women" can't be asked for here, so which shoes women borrow need not be found out.
        return SizeSetRefit.Offered(SizeSetRefit.Basis(pieces, modRoot), bodies, installed: installed ?? [])
                           .Select(c => c.Key).Where(wanted.Contains).ToList();
    }

    /// <summary>Every known body, then the bodies without a table asked for, in the order the size set runs them.</summary>
    internal static IReadOnlyList<SupportedBodies.Listed> AskedListed(IReadOnlyList<string> asked,
                                                                      IReadOnlyList<BodyModIndex.Entry> installed)
    {
        var derived = SupportedBodies.Ordered(asked.Where(DerivedBodies.IsKey))
                                     .Select(k => DerivedBodies.Resolve(k, installed) is { } d
                                                      ? new SupportedBodies.Listed(k, d.Label, d.Male, d.From)
                                                      : new SupportedBodies.Listed(k, DerivedBodies.LabelOf(k),
                                                                                   DerivedBodies.RaceOf(k) == "0101"));
        var listed = SupportedBodies.CuratedListed.ToList();
        // Women's before men's, as the panel lists them.
        var women = listed.Where(l => !l.Male).Concat(derived.Where(d => !d.Male));
        var men = listed.Where(l => l.Male).Concat(derived.Where(d => d.Male));
        return [.. women, .. men];
    }

    /// <summary>
    /// Make every size. Long: minutes per piece. Fills <paramref name="runLog"/> as it goes, so a run stopped by
    /// <paramref name="ct"/>, or by an error nothing below caught, still tells what it saved; neither is thrown.
    /// </summary>
    internal static Outcome Run(Inputs inputs, SizeSetRefit.RunLog runLog, Action<string> progress, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        try
        {
            return RunCore(inputs, runLog, progress, ct, total);
        }
        catch (PenumbraModMeta.ManifestInUseException e)
        {
            inputs.Log.Warning(e, "[Proteus] size set: {0}'s manifest is in use", inputs.ModRoot);
            return new Outcome(inputs.Keys, "manifest-in-use", e.Message, null, false, [], [], total.Elapsed.TotalSeconds, 0, 0,
                               inputs.MadeOn, inputs.MadeOnSize);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            // Still an outcome: what was saved before it stopped stands in runLog, and the batch must be able to sort
            // this mod. Said as "unexpected", with the exception, which the log has in full.
            inputs.Log.Error(e, "[Proteus] size set: {0} stopped", inputs.ModRoot);
            return new Outcome(inputs.Keys, "unexpected", $"{e.GetType().Name}: {e.Message}", null, false, [], [],
                               total.Elapsed.TotalSeconds, 0, 0, inputs.MadeOn, inputs.MadeOnSize);
        }
    }

    private static Outcome RunCore(Inputs inputs, SizeSetRefit.RunLog runLog, Action<string> progress, CancellationToken ct,
                                   Stopwatch total)
    {
        string root = inputs.ModRoot;
        Outcome Refused(string code, string why, IReadOnlyList<string>? keys = null)
            => new(keys ?? inputs.Keys, code, why, null, false, [], [], total.Elapsed.TotalSeconds, 0, 0, inputs.MadeOn,
                   inputs.MadeOnSize);
        // First: the readable check answers "unreadable" for a held file too.
        PenumbraModMeta.ThrowIfHeld(root);
        if (!PenumbraModMeta.HasReadableManifest(root))
            return Refused("manifest-unreadable", $"{PenumbraModMeta.MetaFile} could not be read");
        if (PenumbraModMeta.ReadFileVersion(root) is var version && version < PenumbraModMeta.LegacyFileVersion)
            return Refused("version-too-old", $"FileVersion {version} is older than {PenumbraModMeta.LegacyFileVersion}");

        // ── the bodies: every folder under the mod folder, by name, read as the panel's index reads them ──
        progress("Finding the bodies");
        var scan = Stopwatch.StartNew();
        IReadOnlyCollection<string>? dirs = inputs.ModDirs != null && inputs.MadeOn != null
            ? [.. inputs.ModDirs, inputs.MadeOn]
            : inputs.ModDirs;
        var bodies = ScanBodies(inputs.ModsRoot, dirs);
        double scanSeconds = scan.Elapsed.TotalSeconds;
        // A "Made on" that is no body mod is a mistake in the command, said before anything is converted or read.
        if (inputs.MadeOn is { } madeOn && !bodies.Any(b => string.Equals(b.Dir, madeOn, StringComparison.OrdinalIgnoreCase)))
            return Refused("made-on-not-a-body", $"--made-on {madeOn} is not a body mod");

        // ── the pieces, read off the mod as it is: v3 reads too ──
        var dropped = new List<string>();
        var (pieces, endsLeftOut, _) = SizeSetRefit.ReadPieces(root, inputs.ReadGameFile, inputs.Ends, dropped.Add,
                                                                accessories: inputs.Accessories);
        var keys = RunKeys(pieces, inputs.Keys, inputs.Men, root, bodies);
        var bodyKeys = keys.Select(k => SizeSetKey.Parse(k).Body).Distinct().ToList();
        var bodyMods = BodyModsOf(bodyKeys, bodies);
        var missing = bodyKeys.Where(k => !SupportedBodies.Installed(k, bodies)).ToList();
        // A folder asked for that is a known body's: said which key to ask for instead — only when that key finds its
        // body here, never pointing at one that would be missing too.
        foreach (string key in missing.Where(DerivedBodies.IsKey))
            if (bodies.FirstOrDefault(b => string.Equals(b.Dir, DerivedBodies.LabelOf(key), StringComparison.OrdinalIgnoreCase)) is { } held
                && DerivedBodies.Excluded(held, bodies) is { } known && SupportedBodies.Installed(known.Key, bodies))
                inputs.Log.Warning("[Proteus] size set: --bodies {0}: {1} is {2}, which has a size list of its own; ask for {3}",
                                   key, held.Dir, known.Label, known.Key);
        if (pieces.Count == 0)
        {
            // Nothing to size: said as the panel says it, and the mod left exactly as it was — not even converted. The run
            // that logs what was left out as the game's never comes, so it is logged here.
            foreach (string path in dropped)
                inputs.Log.Debug("[Proteus] size set: {0} is the game's own model or a copy of it, not a piece", path);
            // Shoes and gloves left out by --no-ends are said here: SizeSetRefit.Run, which says them otherwise, never runs.
            SizeSetRefit.SayEndsLeftOut(runLog, endsLeftOut);
            SizeSetRefit.NoPieces(runLog);
            return new Outcome(keys, null, null, null, false, bodyMods, missing, total.Elapsed.TotalSeconds, scanSeconds, 0,
                               inputs.MadeOn, inputs.MadeOnSize);
        }

        // ── a v3 work copy becomes v4, now that there is something to write ──
        // The pieces read off it are only used for what the mod offers; the run reads them again from the v4 manifest.
        PenumbraModMeta.MigrationOutcome? migrated = null;
        var migrate = Stopwatch.StartNew();
        if (PenumbraModMeta.IsLegacyFolder(root))
            try
            {
                migrated = PenumbraModMeta.MigrateWorkCopy(root, inputs.ModsRoot);
                if (migrated is { Leftover.Count: > 0 } left)
                    runLog.Warnings.Add($"v3 files left after the conversion (no longer read): {string.Join(", ", left.Leftover)}");
            }
            catch (PenumbraModMeta.MigrationRefusedException e)
            {
                return Refused(e.Code == "forbidden-root" ? "migration-failed" : e.Code, e.Message, keys);
            }
        double migrateSeconds = migrate.Elapsed.TotalSeconds;

        bool cancelled = false;
        try
        {
            SizeSetRefit.Run(Request(inputs, keys, bodies), runLog, inputs.UvRemap, inputs.Log, progress, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
        }
        return new Outcome(keys, null, null, migrated, cancelled, bodyMods, missing, total.Elapsed.TotalSeconds,
                           scanSeconds, migrateSeconds, inputs.MadeOn, inputs.MadeOnSize);
    }

    internal static SizeSetRefit.Request Request(Inputs inputs, IReadOnlyList<string> keys, IReadOnlyList<BodyModIndex.Entry> bodies)
    {
        var gameBodies = SizeSetRefit.GameBodies(keys, inputs.ReadGameFile, inputs.Ends);
        string mensBase = OtherRaceWearer.BaseSkeletonPath(CrossSexRefit.Men);
        var across = SizeSetRefit.MensKeys(keys).Count > 0
            ? new SizeSetRefit.AcrossInputs(path => inputs.MensSkeleton != null
                                                    && string.Equals(path, mensBase, StringComparison.OrdinalIgnoreCase)
                                                    ? inputs.MensSkeleton : null)
            : null;
        return new SizeSetRefit.Request(inputs.ModRoot, keys, Yas: true, Remake: inputs.Remake, bodies, inputs.ReadGameFile,
                                        inputs.Ends, race => gameBodies.GetValueOrDefault(race), Piercings: false, across,
                                        inputs.MadeOn, MadeOnSize: inputs.MadeOn != null ? inputs.MadeOnSize : null,
                                        Accessories: inputs.Accessories, LegsFrom: inputs.LegsFrom,
                                        // Beside the work copy, which is outside Penumbra's mod folder.
                                        RetireBrushTo: inputs.ModRoot.TrimEnd('\\', '/') + ".retired-brush");
    }

    /// <summary>
    /// The body mods under Penumbra's mod folder, read as the panel's index reads Penumbra's list: by folder NAME — what
    /// a refit records, and what may travel in a pack — each called what its manifest calls it.
    /// </summary>
    /// <param name="modDirs">The folders to look in; null for every one.</param>
    internal static IReadOnlyList<BodyModIndex.Entry> ScanBodies(string modsRoot, IReadOnlyCollection<string>? modDirs = null)
    {
        var dirs = (modDirs ?? Directory.GetDirectories(modsRoot).Select(Path.GetFileName).OfType<string>().ToList())
                   .Select(d => Path.GetFileName(d.TrimEnd('\\', '/')))
                   .Distinct(StringComparer.OrdinalIgnoreCase)
                   .ToDictionary(d => d, d => NameOf(Path.Combine(modsRoot, d)) ?? d, StringComparer.OrdinalIgnoreCase);
        return new BodyModIndex().Refresh(dirs, modsRoot);
    }

    /// <summary>Which folder each body's plain and YAS rows resolve to, as the run finds them.</summary>
    internal static List<BodyMod> BodyModsOf(IEnumerable<string> keys, IReadOnlyList<BodyModIndex.Entry> bodies)
    {
        var rows = new List<BodyMod>();
        foreach (string key in keys)
            foreach (string slot in new[] { "_top", "_dwn" })
                foreach (bool yas in new[] { false, true })
                    if (SupportedBodies.Of(key, slot, yas, bodies) is { } body)
                        rows.Add(new BodyMod(key, slot, yas, SupportedBodies.Find(body, bodies)?.Dir));
        return rows;
    }

    /// <summary>What Penumbra would call a mod: its manifest's Name, or null when that cannot be read.</summary>
    private static string? NameOf(string modRoot)
    {
        try
        {
            string path = Path.Combine(modRoot, PenumbraModMeta.MetaFile);
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Name", out var n)
                   && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
