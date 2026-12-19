using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Proteus.Interop;

namespace Proteus.Services.OldBiboSkin;

/// <summary>
/// The decisions of the old Bibo skin fix (plan old-bibo-skin), apart from the vote (<see cref="OldBiboSkinFit"/>) and
/// the write (<see cref="OldBiboSkinWriter"/>): which names are candidates, which game paths are asked in the one IPC
/// hop, what "served" means on each side of the race gate, and what the collections must hold. Pure but for the hop's
/// injected <see cref="IHopIo"/>.
/// </summary>
internal static class OldBiboSkinPlan
{
    // ── names ───────────────────────────────────────────────────────────────

    /// <summary>A body-skin material named <c>_b</c>, as a model's material table spells it.</summary>
    internal static readonly Regex SkinB = new(@"^/mt_c(?<race>\d{4})b(?<body>\d{4})_b\.mtrl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SkinBibo = new(@"^/mt_c\d{4}b\d{4}_bibo\.mtrl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ModelPath = new(
        @"^chara/(?:equipment|accessory)/(?<tag>[ea])(?<set>\d{4})/model/c(?<race>\d{4})[ea]\d{4}_(?<suffix>[a-z]{3})\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BodySkinPath = new(
        @"^chara/human/c(?<race>\d{4})/obj/body/b(?<body>\d{4})/material/v(?<v>\d{4})/mt_c\k<race>b\k<body>_(?<suffix>[a-z0-9]+)\.mtrl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> WomensRaces =
        ["0201", "0401", "0601", "0801", "1001", "1201", "1401", "1601", "1801"];

    internal static bool IsWomensRace(string? race) => race != null && WomensRaces.Contains(race);

    /// <summary>The <c>_bibo</c> name of a <see cref="SkinB"/> name, the stem kept.</summary>
    internal static string BiboNameOf(string name) => name[..^"_b.mtrl".Length] + "_bibo.mtrl";

    /// <summary>The race code of an equipment or accessory model's game path, or null.</summary>
    internal static string? ModelRaceOf(string gamePath)
        => ModelPath.Match(Norm(gamePath)) is { Success: true } m ? m.Groups["race"].Value : null;

    /// <summary>The race code a <see cref="SkinB"/> name spells, or null.</summary>
    internal static string? NameRaceOf(string name) => SkinB.Match(name) is { Success: true } m ? m.Groups["race"].Value : null;

    private static string BodyIdOf(string name) => SkinB.Match(name).Groups["body"].Value;

    internal static bool IsSkinB(string name) => SkinB.IsMatch(name);
    internal static bool IsSkinBibo(string name) => SkinBibo.IsMatch(name);

    private static string Norm(string p) => p.Replace('\\', '/');

    /// <summary>A body-skin material game path.</summary>
    internal static string SkinPath(string race, string body, int folder, string suffix)
        => $"chara/human/c{race}/obj/body/b{body}/material/v{folder:D4}/mt_c{race}b{body}_{suffix}.mtrl";

    // ── served ──────────────────────────────────────────────────────────────

    private static bool IsEcho(string asked, string resolved)
        => string.Equals(Norm(asked), Norm(resolved), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Strict served (decision 5a): an answer that is rooted once Penumbra's prefix is stripped, is not the path asked,
    /// and names an existing file.
    /// </summary>
    internal static bool IsServed(string asked, string? resolved, Func<string, bool> exists)
    {
        if (string.IsNullOrEmpty(resolved) || IsEcho(asked, resolved)) return false;
        var file = ShaderUpgradePlan.StripPenumbraPrefix(resolved);
        return Path.IsPathRooted(file) && exists(file);
    }

    /// <summary>The swap target when Penumbra answered with another game path (a FileSwap), else null.</summary>
    internal static string? SwapTarget(string asked, string? resolved)
    {
        if (string.IsNullOrEmpty(resolved) || IsEcho(asked, resolved)) return null;
        return Path.IsPathRooted(ShaderUpgradePlan.StripPenumbraPrefix(resolved)) ? null : Norm(resolved);
    }

    /// <summary>
    /// Whether the <c>_b</c> name loads (decision 5a, the old side): every answer but an echo counts — a swap, and a null
    /// or failed answer, on the safe side — and an echo counts only when the game's own data has the file.
    /// </summary>
    internal static bool LoadsB(string asked, string? resolved, Func<string, bool> gameHas)
    {
        if (string.IsNullOrEmpty(resolved)) return true;
        return !IsEcho(asked, resolved) || gameHas(asked);
    }

    /// <summary>
    /// Whether the <c>_bibo</c> name loads (decision 5a, the new side): strict served, or a swap whose target is strict
    /// served in <paramref name="swapResolved"/>. A swap of a swap, a swap to an echoed target and no answer are not.
    /// </summary>
    internal static bool ServesBibo(string asked, string? resolved, IReadOnlyDictionary<string, string?>? swapResolved,
                                    Func<string, bool> exists)
        => IsServed(asked, resolved, exists)
           || (SwapTarget(asked, resolved) is { } target && swapResolved != null
               && swapResolved.TryGetValue(target, out var r2) && IsServed(target, r2, exists));

    /// <summary>The file that serves the <c>_bibo</c> name (through a swap when that is how), or null.</summary>
    internal static (string GamePath, string File)? BiboFile(string asked, string? resolved,
                                                            IReadOnlyDictionary<string, string?>? swapResolved,
                                                            Func<string, bool> exists)
    {
        if (IsServed(asked, resolved, exists)) return (asked, ShaderUpgradePlan.StripPenumbraPrefix(resolved!));
        if (SwapTarget(asked, resolved) is { } target && swapResolved != null
            && swapResolved.TryGetValue(target, out var r2) && IsServed(target, r2, exists))
            return (target, ShaderUpgradePlan.StripPenumbraPrefix(r2!));
        return null;
    }

    // ── reasons ─────────────────────────────────────────────────────────────

    internal enum Left
    {
        NotWomens, SharedPath, BiboNotServed, OtherCollections, SettingsUnreadable, MixedNames, ModShipsSkin, Declined,
        LaterEdit, NoBiboBody, OffBody, TooLittleSkin, NotBiboLayout, MapsMissing, Unreadable, Changed, WriteFailed,
        RecordUnreadable,
    }

    internal static string ReasonName(Left reason) => reason switch
    {
        Left.NotWomens => "not-womens",
        Left.SharedPath => "shared-path",
        Left.BiboNotServed => "bibo-not-served",
        Left.OtherCollections => "other-collections",
        Left.SettingsUnreadable => "settings-unreadable",
        Left.MixedNames => "mixed-names",
        Left.ModShipsSkin => "mod-ships-skin",
        Left.Declined => "declined",
        Left.LaterEdit => "later-edit",
        Left.NoBiboBody => "no-bibo-body",
        Left.OffBody => "off-body",
        Left.TooLittleSkin => "too-little-skin",
        Left.NotBiboLayout => "not-bibo-layout",
        Left.MapsMissing => "maps-missing",
        Left.Unreadable => "unreadable",
        Left.Changed => "changed",
        Left.WriteFailed => "write-failed",
        _ => "record-unreadable",
    };

    internal static Left? ReasonOf(OldBiboSkinFit.Verdict verdict) => verdict switch
    {
        OldBiboSkinFit.Verdict.Bibo => null,
        OldBiboSkinFit.Verdict.NotBibo => Left.NotBiboLayout,
        OldBiboSkinFit.Verdict.TooLittleSkin => Left.TooLittleSkin,
        OldBiboSkinFit.Verdict.OffBody => Left.OffBody,
        OldBiboSkinFit.Verdict.NoBiboBody => Left.NoBiboBody,
        _ => Left.MapsMissing,
    };

    // ── a candidate and its cheap gates ─────────────────────────────────────

    /// <summary>One worn model file of a mod with women's <c>_b</c> skin names, past the cheap gates.</summary>
    /// <param name="Races">Every model race the mod redirects the file at (the worn one included).</param>
    /// <param name="Names">The <c>_b</c> names to judge: women's race codes only.</param>
    /// <param name="DrawnB">Every body-skin material game path the resource map shows drawn (the gate memo's key).</param>
    internal sealed record Candidate(string ModRoot, string Rel, string File, string ModelGamePath, string Race,
                                     IReadOnlyList<string> Races, IReadOnlyList<string> Names, string Hash,
                                     IReadOnlyList<string> DrawnB)
    {
        internal string ModDir => Path.GetFileName(ModRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    /// <summary>The cheap gates (decision 15, steps 2–5) on one parsed worn model; null names mean it passed.</summary>
    /// <param name="materials">The model's material names.</param>
    /// <param name="modelPathsOfFile">Every model game path the mod redirects this file at; empty when unknown.</param>
    internal static Left? CheapGates(IReadOnlyList<string> materials, string wornModelPath,
                                     IReadOnlyList<string> modelPathsOfFile, bool declined,
                                     out List<string> names, out List<string> races)
    {
        names = [];
        races = [];
        var race = ModelRaceOf(wornModelPath);
        names = materials.Where(IsSkinB).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return Left.NotWomens;
        if (!IsWomensRace(race)) return Left.NotWomens;
        names = names.Where(n => IsWomensRace(NameRaceOf(n))).ToList();
        if (names.Count == 0) return Left.NotWomens;

        races = [race!];
        foreach (var p in modelPathsOfFile)
        {
            var r = ModelRaceOf(p);
            if (!IsWomensRace(r)) return Left.SharedPath;
            if (!races.Contains(r!)) races.Add(r!);
        }
        if (materials.Any(IsSkinBibo)) return Left.MixedNames;
        if (declined) return Left.Declined;
        return null;
    }

    // ── the hop ─────────────────────────────────────────────────────────────

    /// <summary>The framework-thread reads of the hop.</summary>
    internal interface IHopIo
    {
        IReadOnlyDictionary<string, string?>? Resolve(IReadOnlyList<string> gamePaths);
        bool GameHas(string gamePath);
        Dictionary<Guid, string>? Collections();
        Guid? PlayerCollection();
        PenumbraBridge.SettingsRead ReadSettings(Guid collection, string modDirectory);
    }

    /// <summary>What one candidate asks: per name the drawn (<c>_b</c>, <c>_bibo</c>) pairs, the race probes, the bodies.</summary>
    internal sealed record Ask(Candidate C, IReadOnlyDictionary<string, IReadOnlyList<(string B, string Bibo)>> Drawn,
                               IReadOnlyList<(string B, string Bibo)> Probes, IReadOnlyList<string> Bodies);

    internal static readonly string[] BodySlots = ["top", "dwn", "glv", "sho"];

    /// <summary>
    /// The paths one candidate asks (decision 5). The game swaps the WEARER's race (and body) into a gear model's skin
    /// material name, so the drawn pairs come from the races the resource map shows the wearer's skin drawn at, not from
    /// the model's race: a Miqo'te woman on a mod that ships only c0201 draws c0801's <c>_b</c>. The race probes cover
    /// every women's race, since any of them can fall through to this model. The bodies are the model race's.
    /// </summary>
    /// <param name="drawnSkins">Every body-skin material game path the resource map shows drawn.</param>
    internal static Ask AskFor(Candidate c, IReadOnlyCollection<string> drawnSkins)
    {
        var skins = drawnSkins.Select(p => (Path: Norm(p), M: BodySkinPath.Match(Norm(p))))
                              .Where(x => x.M.Success && IsWomensRace(x.M.Groups["race"].Value)).ToList();
        var wearerRaces = skins.Select(x => x.M.Groups["race"].Value).Distinct().ToList();
        if (wearerRaces.Count == 0) wearerRaces.Add(c.Race);

        var drawn = new Dictionary<string, IReadOnlyList<(string, string)>>(StringComparer.Ordinal);
        foreach (var name in c.Names)
        {
            var nameBody = BodyIdOf(name);
            var pairs = new List<(string, string)>();
            void Add((string, string) pair) { if (!pairs.Contains(pair)) pairs.Add(pair); }
            foreach (var race in wearerRaces)
            {
                int before = pairs.Count;
                // The _b the game draws for this wearer (its body id swapped in too, so any body of the race).
                foreach (var (path, m) in skins)
                    if (m.Groups["race"].Value == race && m.Groups["suffix"].Value.Equals("b", StringComparison.OrdinalIgnoreCase))
                        Add((path, SkinPath(race, m.Groups["body"].Value, int.Parse(m.Groups["v"].Value), "bibo")));
                if (pairs.Count > before) continue;
                // The _b loads nothing, so the map has none of it: the wearer's own skin of this race says which body and
                // folder the game reads.
                foreach (var (_, m) in skins)
                    if (m.Groups["race"].Value == race)
                    {
                        string body = m.Groups["body"].Value;
                        int v = int.Parse(m.Groups["v"].Value);
                        Add((SkinPath(race, body, v, "b"), SkinPath(race, body, v, "bibo")));
                    }
                if (pairs.Count == before) Add((SkinPath(race, nameBody, 1, "b"), SkinPath(race, nameBody, 1, "bibo")));
            }
            drawn[name] = pairs;
        }

        var probes = new List<(string, string)>();
        foreach (var race in WomensRaces.Order(StringComparer.Ordinal))
            foreach (var body in new[] { "0001", "0101" })
                for (int v = 1; v <= 5; v++)
                    probes.Add((SkinPath(race, body, v, "b"), SkinPath(race, body, v, "bibo")));

        var bodies = BodySlots.Select(s => $"chara/equipment/e0000/model/c{c.Race}e0000_{s}.mdl").ToList();
        return new Ask(c, drawn, probes, bodies);
    }

    /// <summary>What the hop read: answers of both batches, the game-data echoes, the collection reads.</summary>
    internal sealed record HopResult(
        IReadOnlyDictionary<string, string?>? Resolved, IReadOnlyDictionary<string, string?>? Swaps,
        IReadOnlySet<string> GameHas, IReadOnlyList<CollectionRead>? Collections, string? CollectionsFailure);

    /// <summary>One collection's settings for a garment mod and the owner of its <c>_bibo</c>.</summary>
    internal sealed record CollectionRead(Guid Id, string GarmentDir, string? OwnerDir,
                                          PenumbraBridge.SettingsRead Garment, PenumbraBridge.SettingsRead? Owner);

    /// <summary>
    /// The one framework-thread hop (decision 15, step 6) for every ask: a batch of every path, a second for swap targets
    /// only when a swap shows, the game-data check for echoed <c>_b</c> answers, then the collection reads for each
    /// garment whose drawn <c>_bibo</c> is served.
    /// </summary>
    internal static HopResult Hop(IHopIo io, IReadOnlyList<Ask> asks, string modsRoot, Func<string, bool> exists)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string p) { if (seen.Add(p)) paths.Add(p); }
        foreach (var a in asks)
        {
            foreach (var pairs in a.Drawn.Values) foreach (var (b, bibo) in pairs) { Add(b); Add(bibo); }
            foreach (var (b, bibo) in a.Probes) { Add(b); Add(bibo); }
            foreach (var body in a.Bodies) Add(body);
        }
        var resolved = paths.Count > 0 ? io.Resolve(paths) : new Dictionary<string, string?>();
        if (resolved == null) return new HopResult(null, null, new HashSet<string>(), null, "the paths could not be resolved");

        // Swap targets of the _bibo side only: the _b side counts a swap as loading without looking further.
        var targets = new List<string>();
        foreach (var a in asks)
        {
            IEnumerable<string> bibos = a.Drawn.Values.SelectMany(p => p).Select(p => p.Bibo).Concat(a.Probes.Select(p => p.Bibo));
            foreach (var bibo in bibos)
                if (resolved.TryGetValue(bibo, out var r) && SwapTarget(bibo, r) is { } t && !targets.Contains(t, StringComparer.OrdinalIgnoreCase))
                    targets.Add(t);
        }
        IReadOnlyDictionary<string, string?>? swaps = targets.Count > 0 ? io.Resolve(targets) : null;

        var gameHas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in asks)
            foreach (var b in a.Drawn.Values.SelectMany(p => p).Select(p => p.B).Concat(a.Probes.Select(p => p.B)))
                if (resolved.TryGetValue(b, out var r) && !string.IsNullOrEmpty(r) && IsEcho(b, r) && io.GameHas(b))
                    gameHas.Add(b);

        // The collection reads, for the garments whose drawn _bibo is served.
        var pairsWanted = new List<(string Garment, string? Owner)>();
        foreach (var a in asks)
        {
            if (!DrawnBiboServed(a, resolved, swaps, exists, out var files)) continue;
            foreach (var f in files)
            {
                string? owner = HatCompatService.InMods(f, modsRoot, out var ownerRoot, out _) ? Path.GetFileName(ownerRoot) : null;
                if (!pairsWanted.Contains((a.C.ModDir, owner))) pairsWanted.Add((a.C.ModDir, owner));
            }
        }
        if (pairsWanted.Count == 0) return new HopResult(resolved, swaps, gameHas, [], null);

        var collections = io.Collections();
        if (collections == null) return new HopResult(resolved, swaps, gameHas, null, "the collection list could not be read");
        var player = io.PlayerCollection();
        var reads = new List<CollectionRead>();
        foreach (var id in collections.Keys)
        {
            if (player is { } p && p == id) continue;   // the live resolve already shows what the player's collection serves
            foreach (var (garment, owner) in pairsWanted)
            {
                var g = io.ReadSettings(id, garment);
                PenumbraBridge.SettingsRead? o = null;
                if (g.Kind == PenumbraBridge.SettingsReadKind.Ok && g.Settings is { Enabled: true } && owner != null)
                    o = io.ReadSettings(id, owner);
                reads.Add(new CollectionRead(id, garment, owner, g, o));
            }
        }
        return new HopResult(resolved, swaps, gameHas, reads, null);
    }

    private static bool DrawnBiboServed(Ask a, IReadOnlyDictionary<string, string?> resolved,
                                        IReadOnlyDictionary<string, string?>? swaps, Func<string, bool> exists,
                                        out List<string> files)
    {
        files = [];
        foreach (var pairs in a.Drawn.Values)
            foreach (var (_, bibo) in pairs)
            {
                if (BiboFile(bibo, resolved.GetValueOrDefault(bibo), swaps, exists) is not { } f) return false;
                if (!files.Contains(f.File, StringComparer.OrdinalIgnoreCase)) files.Add(f.File);
            }
        return files.Count > 0;
    }

    // ── after the hop ───────────────────────────────────────────────────────

    /// <summary>Who serves one name's <c>_bibo</c> for the wearer.</summary>
    /// <param name="Swapped">Served through a FileSwap of the <c>_bibo</c> path to another game path.</param>
    internal sealed record Served(string GamePath, string? ModDir, string File, bool Swapped = false);

    /// <summary>The gate's verdict on one candidate.</summary>
    /// <param name="Reason">Null: passed.</param>
    /// <param name="Cause">Why, in words, for the log.</param>
    /// <param name="Memoisable">False for a refusal the next walk must try again (an unreadable read).</param>
    internal sealed record Gate(Left? Reason, string Cause, IReadOnlyDictionary<string, Served> ServedByName,
                                IReadOnlyList<string> BodyFiles, bool Memoisable);

    /// <summary>A mod's option groups for the Source split: name, options, and whether it is a Combining group.</summary>
    internal sealed record GroupInfo(string Name, IReadOnlyList<string> Options, bool Combining);

    /// <summary>Where a redirect sits: default data, one (group, option), or a place that cannot be singled out.</summary>
    internal enum SourceKind { Default, Option, Refused }

    /// <summary>
    /// Split a redirect's <see cref="PenumbraModMeta.Redirect.Source"/> into exactly one (group, option) the mod has
    /// (decision 6). A Combining container, a split that fits more than one way, or none, is refused.
    /// </summary>
    internal static (SourceKind Kind, string Group, string Option) ParseSource(string source, IReadOnlyList<GroupInfo>? groups)
    {
        if (source.Length == 0) return (SourceKind.Default, "", "");
        if (groups == null) return (SourceKind.Refused, "", "");
        var fits = new List<(string, string)>();
        int at = -1;
        while ((at = source.IndexOf(" / ", at + 1, StringComparison.Ordinal)) >= 0)
        {
            var g = source[..at];
            var o = source[(at + 3)..];
            foreach (var grp in groups.Where(x => string.Equals(x.Name, g, StringComparison.Ordinal)))
            {
                if (grp.Combining) return (SourceKind.Refused, "", "");
                if (grp.Options.Contains(o, StringComparer.Ordinal)) fits.Add((g, o));
            }
        }
        // A group with no option name ("Group" alone): AddGroup names it so when the option is nameless.
        foreach (var grp in groups.Where(x => string.Equals(x.Name, source, StringComparison.Ordinal)))
            if (grp.Combining) return (SourceKind.Refused, "", "");
        return fits.Count == 1 ? (SourceKind.Option, fits[0].Item1, fits[0].Item2) : (SourceKind.Refused, "", "");
    }

    /// <summary>
    /// The gates after the hop (decision 15, steps 6–7): served everywhere, every race, every collection, and not a mod
    /// shipping its own skin.
    /// </summary>
    /// <param name="ownerRedirects">A mod root's redirects (strict read; null when unreadable).</param>
    /// <param name="ownerGroups">A mod root's option groups (null when unreadable).</param>
    internal static Gate GateAfterHop(Ask a, HopResult hop, string modsRoot, Func<string, bool> exists,
                                      Func<string, IReadOnlyList<PenumbraModMeta.Redirect>?> ownerRedirects,
                                      Func<string, IReadOnlyList<GroupInfo>?> ownerGroups)
    {
        var none = new Dictionary<string, Served>();
        Gate Refuse(Left r, string cause, bool memo = true) => new(r, cause, none, [], memo);
        if (hop.Resolved is not { } resolved)
            return Refuse(Left.BiboNotServed, hop.CollectionsFailure ?? "the paths could not be resolved", memo: false);

        var served = new Dictionary<string, Served>(StringComparer.Ordinal);
        var everyPair = new List<Served>();   // every drawn pair's server: the collection check judges each of them
        foreach (var (name, pairs) in a.Drawn)
            foreach (var (b, bibo) in pairs)
            {
                if (BiboFile(bibo, resolved.GetValueOrDefault(bibo), hop.Swaps, exists) is not { } f)
                    return Refuse(Left.BiboNotServed, $"{bibo} is not served");
                var one = new Served(f.GamePath,
                    HatCompatService.InMods(f.File, modsRoot, out var root, out _) ? Path.GetFileName(root) : null, f.File,
                    !string.Equals(Norm(f.GamePath), Norm(bibo), StringComparison.OrdinalIgnoreCase));
                everyPair.Add(one);
                served.TryAdd(name, one);
            }

        foreach (var (b, bibo) in a.Probes)
            if (LoadsB(b, resolved.GetValueOrDefault(b), hop.GameHas.Contains)
                && !ServesBibo(bibo, resolved.GetValueOrDefault(bibo), hop.Swaps, exists))
                return Refuse(Left.SharedPath, $"{b} loads but {bibo} is not served");

        // Decision 7: a mod that ships its own _b skin keeps it.
        foreach (var pairs in a.Drawn.Values)
            foreach (var (b, _) in pairs)
                if (resolved.GetValueOrDefault(b) is { } rb && IsServed(b, rb, exists)
                    && HatCompatService.InMods(ShaderUpgradePlan.StripPenumbraPrefix(rb), modsRoot, out var bRoot, out _)
                    && string.Equals(Path.GetFullPath(bRoot), Path.GetFullPath(a.C.ModRoot), StringComparison.OrdinalIgnoreCase))
                    return Refuse(Left.ModShipsSkin, $"{b} is served from the mod itself");

        // Decision 6: every other collection that enables the garment must enable the owner with the option serving it.
        if (hop.Collections == null)
            return Refuse(Left.SettingsUnreadable, hop.CollectionsFailure ?? "the collections could not be read", memo: false);
        foreach (var read in hop.Collections.Where(r => string.Equals(r.GarmentDir, a.C.ModDir, StringComparison.OrdinalIgnoreCase)))
        {
            if (read.Garment.Kind == PenumbraBridge.SettingsReadKind.Failed)
                return Refuse(Left.SettingsUnreadable, $"the garment's settings in collection {read.Id} could not be read", false);
            if (read.Garment.Kind == PenumbraBridge.SettingsReadKind.None || read.Garment.Settings is not { Enabled: true })
                continue;
            // A swap's own mod can't be named from the resolve, so whether that collection has it on can't be told.
            if (everyPair.FirstOrDefault(s => s.Swapped) is { } swapped)
                return Refuse(Left.OtherCollections,
                    $"collection {read.Id} enables the garment, and its _bibo is served through a file swap to {swapped.GamePath}");
            if (!everyPair.Any(s => string.Equals(s.ModDir, read.OwnerDir, StringComparison.OrdinalIgnoreCase)))
                continue;   // another owner's pair: judged on its own read
            if (read.OwnerDir == null) return Refuse(Left.OtherCollections, "the _bibo file is not in a mod");
            if (read.Owner is not { } owner || owner.Kind == PenumbraBridge.SettingsReadKind.Failed)
                return Refuse(Left.SettingsUnreadable, $"the owner's settings in collection {read.Id} could not be read", false);
            if (owner.Kind == PenumbraBridge.SettingsReadKind.None || owner.Settings is not { Enabled: true } os)
                return Refuse(Left.OtherCollections, $"collection {read.Id} enables the garment without {read.OwnerDir}");

            foreach (var s in everyPair.Where(s => string.Equals(s.ModDir, read.OwnerDir, StringComparison.OrdinalIgnoreCase)))
            {
                var ownerRoot = Path.Combine(modsRoot, read.OwnerDir);
                if (!HatCompatService.InMods(s.File, modsRoot, out _, out var rel))
                    return Refuse(Left.OtherCollections, "the _bibo file is not in a mod");
                var redirects = ownerRedirects(ownerRoot);
                if (redirects == null) return Refuse(Left.SettingsUnreadable, $"{read.OwnerDir}'s files could not be read", false);
                var places = redirects.Where(r => string.Equals(Norm(r.GamePath), s.GamePath, StringComparison.OrdinalIgnoreCase)
                                                  && string.Equals(Norm(r.File), rel, StringComparison.OrdinalIgnoreCase))
                                      .Select(r => r.Source).Distinct(StringComparer.Ordinal).ToList();
                if (places.Count == 0) return Refuse(Left.OtherCollections, $"{s.GamePath} is not a redirect of {read.OwnerDir} (a swap?)");
                bool any = false;
                foreach (var place in places)
                {
                    var (kind, group, option) = ParseSource(place, ownerGroups(ownerRoot));
                    if (kind == SourceKind.Default) { any = true; break; }
                    if (kind == SourceKind.Option && os.Options.TryGetValue(group, out var chosen)
                        && chosen.Contains(option, StringComparer.Ordinal)) { any = true; break; }
                }
                if (!any) return Refuse(Left.OtherCollections,
                    $"collection {read.Id} enables the garment without the option of {read.OwnerDir} serving {s.GamePath}");
            }
        }

        var bodies = a.Bodies.Where(p => IsServed(p, resolved.GetValueOrDefault(p), exists))
                             .Select(p => ShaderUpgradePlan.StripPenumbraPrefix(resolved[p]!)).ToList();
        return new Gate(null, "", served, bodies, true);
    }

    // ── the memo ────────────────────────────────────────────────────────────

    /// <summary>A file's size and last write, the memo's stamp. Never a read of the bytes.</summary>
    internal readonly record struct Stamp(long Length, long Ticks);

    /// <summary>The parse of one model file: its material names and hash, or unreadable.</summary>
    internal sealed record Parsed(IReadOnlyList<string>? Materials, string Hash);

    /// <summary>The three memo layers (decision 18). Thread-safe.</summary>
    internal sealed class Memo
    {
        private readonly object sync = new();
        private readonly Dictionary<string, (Stamp Stamp, Parsed Parsed)> parse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Gate> gate = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, (OldBiboSkinFit.Verdict, OldBiboSkinFit.Vote?)>> verdict =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> fileOfVerdict = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> fileOfGate = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyDictionary<string, string?>> fallbackModels = new(StringComparer.Ordinal);

        /// <summary>The race fall-through resolve for slots the resource map shows no model of, keyed on the paths asked:
        /// it changes only with what the gate answers change with, so it is cleared with them (EDGE-20).</summary>
        internal IReadOnlyDictionary<string, string?>? FallbackModels(IEnumerable<string> asked)
        {
            lock (sync) return fallbackModels.GetValueOrDefault(FallbackKey(asked));
        }

        internal void FallbackModels(IEnumerable<string> asked, IReadOnlyDictionary<string, string?> resolved)
        {
            lock (sync) fallbackModels[FallbackKey(asked)] = resolved;
        }

        private static string FallbackKey(IEnumerable<string> asked)
            => string.Join("|", asked.Select(p => p.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));

        internal Parsed? Parse(string file, Stamp stamp)
        {
            lock (sync) return parse.TryGetValue(file, out var e) && e.Stamp == stamp ? e.Parsed : null;
        }

        internal void Parse(string file, Stamp stamp, Parsed parsed) { lock (sync) parse[file] = (stamp, parsed); }

        internal static string GateKey(string modRoot, string rel, IEnumerable<string> drawnB)
            => modRoot.ToLowerInvariant() + "|" + rel.ToLowerInvariant() + "|"
               + string.Join(",", drawnB.Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal));

        internal Gate? GateOf(string key) { lock (sync) return gate.GetValueOrDefault(key); }

        internal void GateOf(string key, string file, Gate g)
        {
            if (!g.Memoisable) return;
            lock (sync) { gate[key] = g; fileOfGate[key] = file; }
        }

        internal Dictionary<string, (OldBiboSkinFit.Verdict, OldBiboSkinFit.Vote?)>? VerdictOf(string key)
        {
            lock (sync) return verdict.GetValueOrDefault(key);
        }

        internal void VerdictOf(string key, string file, Dictionary<string, (OldBiboSkinFit.Verdict, OldBiboSkinFit.Vote?)> v)
        {
            lock (sync) { verdict[key] = v; fileOfVerdict[key] = file; }
        }

        /// <summary>Equip, collection, setting and mod-move changes: the served and collection answers may differ now.</summary>
        internal void ClearGates() { lock (sync) { gate.Clear(); fileOfGate.Clear(); fallbackModels.Clear(); } }

        /// <summary>A mod moved: every path may have.</summary>
        internal void ClearAll()
        {
            lock (sync)
            {
                parse.Clear(); gate.Clear(); verdict.Clear(); fileOfGate.Clear(); fileOfVerdict.Clear(); fallbackModels.Clear();
            }
        }

        /// <summary>"Fix what I'm wearing now": the gate and verdict entries of these files go (decision 18).</summary>
        internal void ForgetFiles(IEnumerable<string> files)
        {
            var set = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (sync)
            {
                fallbackModels.Clear();   // the worn slots' fall-through is looked at again too
                foreach (var k in fileOfGate.Where(kv => set.Contains(kv.Value)).Select(kv => kv.Key).ToList())
                { gate.Remove(k); fileOfGate.Remove(k); }
                foreach (var k in fileOfVerdict.Where(kv => set.Contains(kv.Value)).Select(kv => kv.Key).ToList())
                { verdict.Remove(k); fileOfVerdict.Remove(k); }
            }
        }
    }
}
