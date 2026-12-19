using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using static Proteus.Services.OldBiboSkin.OldBiboSkinPlan;

namespace Proteus.Services.OldBiboSkin;

/// <summary>
/// The old Bibo skin fix as a stage of the Gear variants walk (plan old-bibo-skin, decision 14): worker side, given what
/// the walk read on the framework thread. Cheapest first (decision 15): the parse memo, the names, the races, the declines,
/// then one IPC hop (<see cref="OldBiboSkinPlan.Hop"/>) only for what passed and is not memoised, then the vote, then a
/// fresh hop before any write whose pass came from the memo, then <see cref="OldBiboSkinWriter.Apply"/>.
/// </summary>
internal sealed class OldBiboSkinStage
{
    /// <summary>The worker-side reads, injected so the tests count them.</summary>
    internal interface IIo
    {
        Stamp? Stat(string file);
        /// <summary>A model's bytes (a garment or a body piece), or null.</summary>
        byte[]? Read(string file);
        bool Exists(string file);
        IReadOnlyList<PenumbraModMeta.Redirect>? Redirects(string modRoot);
        IReadOnlyList<GroupInfo>? Groups(string modRoot);
        /// <summary>The bibo → gen3 converter, loading the map on first use; null when it is missing.</summary>
        UVRemapService.UvConversion? ToGen3();
        Stamp? MapStamp();
        /// <summary>The other body models of a body mod for one race, for the size fallback.</summary>
        IEnumerable<string> SizeFiles(string bodyModRoot, string race);
    }

    /// <summary>One worn slot as the walk read it.</summary>
    /// <param name="ModelGamePath">The model's game path from the resource map; null when the map has none.</param>
    /// <param name="ModelResolved">What that path resolved to, Penumbra's prefix stripped or not; null when none.</param>
    /// <param name="SetTag">"e6109", "a0021"…</param>
    internal sealed record WornSlot(string? ModelGamePath, string? ModelResolved, string SetTag, string Suffix, bool Glasses);

    /// <summary>What a walk hands the stage.</summary>
    internal sealed record Inputs(string ModsRoot, string? ManagedRoot, Func<string, bool> IsProteusPack,
                                  Dictionary<string, HashSet<string>> ResourceMap, IReadOnlyList<WornSlot> Worn);

    /// <summary>One file renamed, as the harness shows it.</summary>
    internal sealed record RenamedRow(string ModDir, string File, IReadOnlyList<string> GamePaths,
                                      IReadOnlyList<(string From, string To, Served? Served)> Names, OldBiboSkinFit.Vote? Vote);

    internal sealed record LeftRow(string ModDir, string File, string Reason, OldBiboSkinFit.Vote? Vote);

    /// <summary>What a run did.</summary>
    /// <param name="Changed">Mod roots written, with the number of files.</param>
    internal sealed record Outcome(Dictionary<string, int> Changed, List<RenamedRow> Renamed, List<LeftRow> Left,
                                   int Restored = 0, int Kept = 0, int Refused = 0, bool NothingRecorded = false,
                                   string Message = "");

    private readonly IIo io;
    private readonly IHopIo hopIo;
    private readonly Func<Func<HopResult>, HopResult> onFramework;
    private readonly IPluginLog? log;

    internal Memo Memo { get; } = new();

    /// <summary>The hops run (the tests count them).</summary>
    internal int Hops { get; private set; }

    internal OldBiboSkinStage(IIo io, IHopIo hopIo, Func<Func<HopResult>, HopResult> onFramework, IPluginLog? log)
    {
        this.io = io;
        this.hopIo = hopIo;
        this.onFramework = onFramework;
        this.log = log;
    }

    // ── the worn files ──────────────────────────────────────────────────────

    private sealed record WornFile(string ModRoot, string Rel, string File, string ModelGamePath);

    private static readonly Regex DrawnSkin = new(@"^chara/human/c\d{4}/obj/body/b\d{4}/material/v\d{4}/mt_c\d{4}b\d{4}_[a-z0-9]+\.mtrl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WearerRace = new(@"^chara/human/c(?<race>\d{4})/obj/body/",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The worn mod files: each slot's model from the resource map or, for a slot the map has no model of (decision 19),
    /// the first served model along the wearer's race fall-through. Game files, Proteus's own mod, Proteus packs, glasses
    /// and set 0 are never candidates.
    /// </summary>
    private List<WornFile> WornFiles(Inputs inp, IReadOnlyCollection<string> drawnSkins)
    {
        var files = new List<WornFile>();
        var missing = new List<WornSlot>();
        foreach (var w in inp.Worn)
        {
            if (w.Glasses || w.SetTag.EndsWith("0000", StringComparison.Ordinal)) continue;
            if (w.ModelGamePath == null || w.ModelResolved == null) { missing.Add(w); continue; }
            if (FileOf(w.ModelGamePath, w.ModelResolved, inp) is { } f) files.Add(f);
        }
        if (missing.Count == 0) return files;

        var race = drawnSkins.Select(p => WearerRace.Match(p.Replace('\\', '/'))).FirstOrDefault(m => m.Success)?.Groups["race"].Value;
        if (!IsWomensRace(race)) return files;
        var chains = new Dictionary<WornSlot, List<string>>();
        var asked = new List<string>();
        foreach (var w in missing)
        {
            var chain = new List<string>();
            for (int n = ModelRace.Index(race) ?? 0, guard = 0; n > 0 && guard < 8; n = ModelRace.Fallback(n), guard++)
            {
                var code = $"{n:D2}01";
                if (!IsWomensRace(code)) break;   // a men's model is never renamed anyway
                var kind = w.SetTag[0] == 'a' ? "accessory" : "equipment";
                chain.Add($"chara/{kind}/{w.SetTag}/model/c{code}{w.SetTag}_{w.Suffix}.mdl");
            }
            chains[w] = chain;
            asked.AddRange(chain);
        }
        if (asked.Count == 0) return files;
        var resolved = Memo.FallbackModels(asked);
        if (resolved == null)
        {
            Hops++;
            resolved = onFramework(() => new HopResult(hopIo.Resolve(asked.Distinct(StringComparer.OrdinalIgnoreCase).ToList()),
                                                       null, new HashSet<string>(), [], null)).Resolved;
            if (resolved == null) return files;   // unresolvable: not remembered, the next walk asks again
            Memo.FallbackModels(asked, resolved);
        }
        foreach (var (w, chain) in chains)
            foreach (var p in chain)
                if (IsServed(p, resolved.GetValueOrDefault(p), io.Exists))
                {
                    if (FileOf(p, resolved[p]!, inp) is { } f) files.Add(f);
                    break;
                }
        return files;
    }

    private static WornFile? FileOf(string gamePath, string resolved, Inputs inp)
    {
        if (ShaderUpgradePlan.Classify(gamePath, resolved, inp.ModsRoot, inp.ManagedRoot, inp.IsProteusPack)
            != ShaderUpgradePlan.Source.Mod)
            return null;
        var file = ShaderUpgradePlan.StripPenumbraPrefix(resolved);
        return HatCompatService.InMods(file, inp.ModsRoot, out var root, out var rel)
            ? new WornFile(root, rel, file, gamePath.Replace('\\', '/')) : null;
    }

    /// <summary>The files of the worn pieces (for "Fix what I'm wearing now" and Undo).</summary>
    internal List<(string ModRoot, string Rel, string File)> WornModFiles(Inputs inp)
        => WornFiles(inp, DrawnSkins(inp)).Select(f => (f.ModRoot, f.Rel, f.File)).Distinct().ToList();

    private static List<string> DrawnSkins(Inputs inp)
        => inp.ResourceMap.Values.SelectMany(g => g).Select(g => g.Replace('\\', '/'))
              .Where(g => DrawnSkin.IsMatch(g)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private Parsed? ParseOf(string file)
    {
        if (io.Stat(file) is not { } stamp) return null;
        if (Memo.Parse(file, stamp) is { } hit) return hit;
        var bytes = io.Read(file);
        if (bytes == null) return null;
        Parsed parsed;
        try { parsed = new Parsed(SecondSkinWriter.Parse(bytes).MatNames.ToList(), OldBiboSkinWriter.Sha256(bytes)); }
        catch (Exception) { parsed = new Parsed(null, OldBiboSkinWriter.Sha256(bytes)); }
        Memo.Parse(file, stamp, parsed);
        return parsed;
    }

    // ── a run ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Judge and rename what is worn. <paramref name="mayWrite"/> is asked before each file and by the writer itself
    /// (the switch, the plugin's disposal). <paramref name="fixNow"/> first lifts the declines of the worn files and
    /// forgets their gate and vote memos.
    /// </summary>
    internal Outcome Run(Inputs inp, Func<bool> mayWrite, bool fixNow)
    {
        var changed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var renamed = new List<RenamedRow>();
        var left = new List<LeftRow>();
        var drawnSkins = DrawnSkins(inp);
        var worn = WornFiles(inp, drawnSkins).DistinctBy(f => f.File, StringComparer.OrdinalIgnoreCase).ToList();

        if (fixNow)
        {
            foreach (var g in worn.GroupBy(f => f.ModRoot, StringComparer.OrdinalIgnoreCase))
                OldBiboSkinWriter.ClearDeclines(g.Key, g.Select(f => f.Rel));
            Memo.ForgetFiles(worn.Select(f => f.File));
        }

        // Cheap gates (decision 15, steps 1–5).
        var candidates = new List<Candidate>();
        foreach (var f in worn)
        {
            var modDir = Path.GetFileName(f.ModRoot);
            var parsed = ParseOf(f.File);
            if (parsed?.Materials is not { } materials)
            {
                left.Add(new LeftRow(modDir, f.Rel, ReasonName(Left.Unreadable), null));
                continue;
            }

            var record = OldBiboSkinWriter.ReadRecord(f.ModRoot, out var recordState);
            if (recordState == OldBiboSkinWriter.RecordState.Unreadable)
            {
                if (materials.Any(IsSkinB)) left.Add(new LeftRow(modDir, f.Rel, ReasonName(Left.RecordUnreadable), null));
                continue;
            }
            if (record?.Find(f.Rel) != null)
            {
                switch (OldBiboSkinWriter.Reconcile(f.ModRoot, f.Rel, parsed.Hash))
                {
                    case OldBiboSkinWriter.Standing.Ours:
                        renamed.Add(RowOf(f, record.Find(f.Rel)!, null, null));
                        continue;
                    case OldBiboSkinWriter.Standing.LaterEdit:
                        left.Add(new LeftRow(modDir, f.Rel, ReasonName(Left.LaterEdit), null));
                        continue;
                }
            }
            if (!materials.Any(IsSkinB)) continue;   // nothing to judge: not listed

            var redirects = io.Redirects(f.ModRoot);
            if (redirects == null)
            {
                left.Add(new LeftRow(modDir, f.Rel, ReasonName(Left.Unreadable), null));
                continue;
            }
            var modelPaths = redirects.Where(r => string.Equals(OldBiboSkinWriter.Rel(r.File), f.Rel, StringComparison.OrdinalIgnoreCase)
                                                  && r.GamePath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                                      .Select(r => r.GamePath.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var why = CheapGates(materials, f.ModelGamePath, modelPaths, OldBiboSkinWriter.IsDeclined(f.ModRoot, f.Rel),
                                 out var names, out var races);
            if (why is { } r0)
            {
                left.Add(new LeftRow(modDir, f.Rel, ReasonName(r0), null));
                continue;
            }
            var race = ModelRaceOf(f.ModelGamePath)!;
            // Every drawn body skin keys the gate memo: the wearer's race, body and folder decide what AskFor asks.
            var drawnB = drawnSkins.ToList();
            candidates.Add(new Candidate(f.ModRoot, f.Rel, f.File, f.ModelGamePath, race, races, names, parsed.Hash, drawnB));
        }
        if (candidates.Count == 0) return new Outcome(changed, renamed, left);

        // The hop, for the candidates the gate memo misses (decision 15, step 6).
        var gates = new Dictionary<Candidate, (Gate Gate, bool FromMemo)>();
        var asks = new Dictionary<Candidate, Ask>();
        foreach (var c in candidates)
        {
            asks[c] = AskFor(c, drawnSkins);
            if (Memo.GateOf(GateKeyOf(c)) is { } g) gates[c] = (g, true);
        }
        var misses = candidates.Where(c => !gates.ContainsKey(c)).ToList();
        if (misses.Count > 0)
            foreach (var (c, g) in FreshGates(misses, asks, inp)) gates[c] = (g, false);

        foreach (var c in candidates)
        {
            if (!mayWrite()) break;
            var (gate, fromMemo) = gates[c];
            if (gate.Reason is { } refused)
            {
                left.Add(new LeftRow(c.ModDir, c.Rel, ReasonName(refused), null));
                continue;
            }

            var votes = VerdictsOf(c, gate, inp.ModsRoot);
            var bibo = votes.Where(kv => kv.Value.Verdict == OldBiboSkinFit.Verdict.Bibo).Select(kv => kv.Key).ToList();
            foreach (var (name, (verdict, vote)) in votes)
                if (ReasonOf(verdict) is { } r && bibo.Count == 0)
                    left.Add(new LeftRow(c.ModDir, c.Rel, ReasonName(r), vote));
            if (bibo.Count == 0) continue;

            // Decision 15, step 9: a write only ever follows a gate pass from a hop of this walk.
            if (fromMemo)
            {
                gate = FreshGates([c], asks, inp)[c];
                if (gate.Reason is { } again)
                {
                    left.Add(new LeftRow(c.ModDir, c.Rel, ReasonName(again), null));
                    continue;
                }
            }
            if (!mayWrite()) break;

            var pairs = bibo.Select(n => (n, BiboNameOf(n))).ToList();
            var applied = OldBiboSkinWriter.Apply(c.ModRoot, c.Rel, pairs, c.Hash, mayWrite, out var message);
            var firstVote = votes[bibo[0]].Vote;
            switch (applied)
            {
                case OldBiboSkinWriter.Applied.Written:
                    changed[c.ModRoot] = changed.GetValueOrDefault(c.ModRoot) + 1;
                    log?.Information("[Proteus] old Bibo skin: {0} in {1} now names {2} (Bibo share {3:0.00}, gen3 {4:0.00}, "
                                   + "matched {5:0.00})", c.Rel, c.ModDir, string.Join(", ", pairs.Select(p => p.Item2)),
                                     firstVote?.Bibo ?? 0, firstVote?.Gen3 ?? 0, firstVote?.Matched ?? 0);
                    if (OldBiboSkinWriter.ReadRecord(c.ModRoot)?.Find(c.Rel) is { } entry)
                        renamed.Add(RowOf(new WornFile(c.ModRoot, c.Rel, c.File, c.ModelGamePath), entry, gate, firstVote));
                    break;
                case OldBiboSkinWriter.Applied.Stopped:
                    break;
                default:
                    var reason = applied switch
                    {
                        OldBiboSkinWriter.Applied.Changed => Left.Changed,
                        OldBiboSkinWriter.Applied.RecordUnreadable => Left.RecordUnreadable,
                        _ => Left.WriteFailed,
                    };
                    log?.Warning("[Proteus] old Bibo skin: {0} in {1} left — {2}", c.Rel, c.ModDir, message);
                    left.Add(new LeftRow(c.ModDir, c.Rel, ReasonName(reason), firstVote));
                    break;
            }
        }
        return new Outcome(changed, renamed, left);
    }

    private static string GateKeyOf(Candidate c) => Memo.GateKey(c.ModRoot, c.Rel, c.DrawnB);

    private RenamedRow RowOf(WornFile f, OldBiboSkinWriter.FileEntry entry, Gate? gate, OldBiboSkinFit.Vote? vote)
    {
        var paths = io.Redirects(f.ModRoot)?.Where(r => string.Equals(OldBiboSkinWriter.Rel(r.File), f.Rel, StringComparison.OrdinalIgnoreCase))
                                            .Select(r => r.GamePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    ?? [f.ModelGamePath];
        return new RenamedRow(Path.GetFileName(f.ModRoot), f.Rel, paths,
            entry.Names.Select(n => (n.From, n.To, gate?.ServedByName.GetValueOrDefault(n.From))).ToList(), vote);
    }

    /// <summary>One hop for <paramref name="cs"/> and the gates on its answers; memoised as decision 18 says.</summary>
    private Dictionary<Candidate, Gate> FreshGates(IReadOnlyList<Candidate> cs, IReadOnlyDictionary<Candidate, Ask> asks,
                                                   Inputs inp)
    {
        Hops++;
        var list = cs.Select(c => asks[c]).ToList();
        var hop = onFramework(() => Hop(hopIo, list, inp.ModsRoot, io.Exists));
        var result = new Dictionary<Candidate, Gate>();
        foreach (var c in cs)
        {
            var g = GateAfterHop(asks[c], hop, inp.ModsRoot, io.Exists, io.Redirects, io.Groups);
            if (g.Reason is { } r && r is Left.SettingsUnreadable or Left.BiboNotServed && !g.Memoisable)
                log?.Warning("[Proteus] old Bibo skin: {0} in {1} left — {2}", c.Rel, c.ModDir, g.Cause);
            Memo.GateOf(GateKeyOf(c), c.File, g);
            result[c] = g;
        }
        return result;
    }

    /// <summary>The vote on each name (decision 2), memoised by the garment's, the bodies' and the map's stamps.</summary>
    private Dictionary<string, (OldBiboSkinFit.Verdict Verdict, OldBiboSkinFit.Vote? Vote)> VerdictsOf(Candidate c, Gate gate,
                                                                                                     string modsRoot)
    {
        var stamps = new List<string> { $"{c.File}|{io.Stat(c.File)}" };
        stamps.AddRange(gate.BodyFiles.Select(b => $"{b}|{io.Stat(b)}"));
        stamps.Add($"map|{io.MapStamp()}");
        var key = string.Join("\n", stamps) + "\n" + string.Join(",", c.Names);
        // A vote the size fallback decided is good only while the sizes it read are unchanged (their stamps, no reads).
        if (Memo.VerdictOf(key) is { } hit
            && (!sizeStamps.TryGetValue(key, out var used) || used == SizeStampsOf(sizeFilesOf.GetValueOrDefault(key) ?? [])))
            return hit;

        var result = new Dictionary<string, (OldBiboSkinFit.Verdict, OldBiboSkinFit.Vote?)>(StringComparer.Ordinal);
        void All(OldBiboSkinFit.Verdict v) { foreach (var n in c.Names) result[n] = (v, null); }

        var pieces = gate.BodyFiles.Select(io.Read).Where(b => b != null).Select(b => OldBiboSkinFit.ReadBody(b!))
                                   .Where(g => g != null).Select(g => g!).ToList();
        if (pieces.Count == 0) { All(OldBiboSkinFit.Verdict.NoBiboBody); Memo.VerdictOf(key, c.File, result); return result; }
        var toGen3 = io.ToGen3();
        if (toGen3 == null) { All(OldBiboSkinFit.Verdict.MapsMissing); return result; }   // not memoised: retried
        var garment = io.Read(c.File);
        if (garment == null) { All(OldBiboSkinFit.Verdict.TooLittleSkin); return result; }

        var body = OldBiboSkinFit.Concat(pieces);
        var grid = new OldBiboSkinFit.Grid(body.Positions);
        OldBiboSkinFit.Geometry? sizes = null;
        OldBiboSkinFit.Grid? sizesGrid = null;
        List<string>? sizeFiles = null;
        foreach (var name in c.Names)
        {
            var skin = OldBiboSkinFit.Read(garment, m => string.Equals(m, name, StringComparison.Ordinal));
            if (skin == null) { result[name] = (OldBiboSkinFit.Verdict.TooLittleSkin, null); continue; }
            var vote = OldBiboSkinFit.Measure(skin, body, grid, toGen3, "worn");
            if (vote is { } v && !OldBiboSkinFit.ShapeFits(v))
            {
                // R6: another size of the same body mod, chosen by shape alone.
                if (sizes == null)
                {
                    sizes = SizesOf(gate.BodyFiles, c.Race, modsRoot, out sizeFiles);
                    if (sizes != null) sizesGrid = new OldBiboSkinFit.Grid(sizes.Positions);
                }
                if (sizes != null)
                    vote = OldBiboSkinFit.PickByShape([vote, OldBiboSkinFit.Measure(skin, sizes, sizesGrid!, toGen3, "every size")]);
            }
            result[name] = (OldBiboSkinFit.Decide(vote), vote);
        }
        Memo.VerdictOf(key, c.File, result);
        lock (sizeStamps)
        {
            if (sizeFiles != null)
            {
                sizeFilesOf[key] = sizeFiles;
                sizeStamps[key] = SizeStampsOf(sizeFiles);
            }
            else
            {
                sizeFilesOf.Remove(key);
                sizeStamps.Remove(key);
            }
        }
        return result;
    }

    /// <summary>Per verdict key whose vote the size fallback decided: the size files read, and their stamps then.</summary>
    private readonly Dictionary<string, List<string>> sizeFilesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> sizeStamps = new(StringComparer.Ordinal);

    private string SizeStampsOf(IEnumerable<string> files) => string.Join("\n", files.Select(f => $"{f}|{io.Stat(f)}"));

    /// <summary>Every Bibo-layout size of the body mods the worn pieces come from, as one reference (size fallback).</summary>
    private OldBiboSkinFit.Geometry? SizesOf(IReadOnlyList<string> bodyFiles, string race, string modsRoot,
                                             out List<string> read)
    {
        read = [];
        var pieces = new List<OldBiboSkinFit.Geometry>();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in bodyFiles)
            if (HatCompatService.InMods(b, modsRoot, out var root, out _)) roots.Add(root);
        int tried = 0;
        foreach (var root in roots)
            foreach (var file in io.SizeFiles(root, race))
            {
                if (tried++ >= OldBiboSkinFit.MaxSizesTried * BodySlots.Length) break;
                read.Add(file);
                if (io.Read(file) is { } bytes && OldBiboSkinFit.ReadBody(bytes) is { } g) pieces.Add(g);
            }
        return pieces.Count > 0 ? OldBiboSkinFit.Concat(pieces) : null;
    }

    // ── undo ────────────────────────────────────────────────────────────────

    /// <summary>"Undo for what I'm wearing": every worn file this feature renamed, put back (decision 12).</summary>
    internal Outcome Undo(Inputs inp, bool decline, Func<bool> mayGoOn)
    {
        var changed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int restored = 0, kept = 0, refused = 0;
        bool anyRecorded = false;
        var messages = new List<string>();
        foreach (var (root, rel, _) in WornModFiles(inp))
        {
            if (!mayGoOn()) break;
            switch (OldBiboSkinWriter.RevertOrForget(root, rel, decline, out var why))
            {
                case OldBiboSkinWriter.Undone.Restored:
                    anyRecorded = true;
                    restored++;
                    changed[root] = changed.GetValueOrDefault(root) + 1;
                    break;
                case OldBiboSkinWriter.Undone.Forgotten:
                    anyRecorded = true;
                    kept++;
                    break;
                case OldBiboSkinWriter.Undone.Refused:
                case OldBiboSkinWriter.Undone.Failed:
                    anyRecorded = true;
                    refused++;
                    messages.Add(why);
                    log?.Warning("[Proteus] old Bibo skin: undo of {0} in {1} — {2}", rel, Path.GetFileName(root), why);
                    break;
            }
        }
        return new Outcome(changed, [], [], restored, kept, refused, !anyRecorded, string.Join(" ", messages.Distinct()));
    }
}
