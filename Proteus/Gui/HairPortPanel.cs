using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Proteus.Interop;
using Proteus.Localization;
using Proteus.Services;
using XivLiveMesh;

namespace Proteus.Gui;

/// <summary>
/// The Body size tool for a hairstyle: "Port to all races". Lists every other race of the hairstyle's sex and what the
/// mod has for it — then, under "Also for the other sex", every race of the other sex, never ticked for the user (the
/// same number is another style there), a Miqo'te race twice when the hairstyle has no ears: as it is, and with the ears of
/// the game's own hairstyle (<see cref="HairEars"/>), or both, which gives the mod a switch for them
/// (<see cref="HairEarsSwitch"/>) — and ports the ticked ones into the same options of the mod (<see cref="HairPortBuilder"/>,
/// <see cref="HairPortWriter"/>). The work runs on a worker; this starts it, shows how far it got, and reloads the mod.
/// </summary>
/// <param name="readGameFile">Reads a game path from the game's own data. Called from workers.</param>
internal sealed class HairPortPanel(Func<string, byte[]?> readGameFile, IPluginLog log)
{
    /// <summary>What the mod has of one race. <see cref="OtherSexAuthored"/>: a race of the other sex, which the mod has
    /// its own model of the hairstyle for (for some race of that sex) — the author's look for that sex, not ours to
    /// replace. <see cref="PortedElsewhere"/>: another hairstyle of the mod has a port of the race in a place this one is
    /// published from, which porting this one there replaces (#71). <see cref="PortedOtherEars"/>: of a race listed twice,
    /// the port there is the other line's, which porting this one adds to. <see cref="NoEars"/>: the game's own hairstyle
    /// has no ears to add.</summary>
    public enum State { Open, Covered, Ported, Stale, NoStyle, OtherSexAuthored, PortedElsewhere, PortedOtherEars, NoEars }

    /// <param name="OtherSex">Listed under "Also for the other sex".</param>
    /// <param name="OwnVersion">A port across the sexes the mod has since made its own model of that sex for: left as it
    /// is, never remade.</param>
    /// <param name="OwnSkeleton">A port across the sexes the mod has since given the race a skeleton of its own for:
    /// its carried skeleton taken out once, never remade.</param>
    /// <param name="PortedFrom">For <see cref="State.PortedElsewhere"/>, the other hairstyle's game path.</param>
    /// <param name="Ears">The race's line "with ears".</param>
    public sealed record Row(ushort Race, State State, bool OtherSex = false, bool OwnVersion = false, bool OwnSkeleton = false,
                             string? PortedFrom = null, bool Ears = false)
    {
        /// <summary>The line's own widget id: a race may have two.</summary>
        internal string Id => $"hairPortRace{Race}{(Ears ? "Ears" : "")}";
    }

    /// <summary>Whether the open model is a hairstyle, whose Body size tool is this panel instead of the garment refit.</summary>
    public static bool Shows(string? gamePath) => gamePath != null && HairPortPlan.Parse(gamePath) != null;

    /// <summary>
    /// One row per other race of the hairstyle's sex, in race order: made by the author, ported (current or out of
    /// date), one the game offers no such hairstyle to, or open to port. Then one per race of the other sex, the same
    /// way — or, with no port there, "the mod has its own version for this sex" when it does. Right after a Miqo'te race,
    /// that race "with ears" when <paramref name="offersEars"/>. While both lines are listed, each is ported when
    /// <see cref="HairEarsSwitch.LinesOf"/> says so; listed once, the line has every port.
    /// </summary>
    /// <param name="gameHas">Whether the game has its own model of this hairstyle for a race.</param>
    /// <param name="isStale">Whether an existing port is out of date.</param>
    /// <param name="serving">The places the hairstyle is published from (<see cref="HairPortBuilder.Serving"/>): a port of
    /// another hairstyle in one of them is <see cref="State.PortedElsewhere"/>. Null: none is looked for.</param>
    /// <param name="offersEars">The hairstyle is published from some place without ears of its own.</param>
    /// <param name="gameHasEars">Whether the game's own model of it for a race has ears to take. Null: every one.</param>
    public static List<Row> Rows(string sourceGamePath, IReadOnlyList<HairPortPlan.Owner> owners, HairPortRecord record,
                                 Func<ushort, bool> gameHas, Func<HairPortRecord.Entry, bool> isStale,
                                 IReadOnlyList<HairPortPlan.Owner>? serving = null, bool offersEars = false,
                                 Func<ushort, bool>? gameHasEars = null)
    {
        var rows = new List<Row>();
        if (HairPortPlan.Parse(sourceGamePath) is not { } at) return rows;
        var authored = HairPortPlan.AuthoredRaces(owners, at.Id).ToHashSet();
        var defaults = owners.FirstOrDefault(o => o.IsDefault);
        bool otherSexAuthored = authored.Any(r => CrossSexRefit.CrossesSex(r, at.Race));
        foreach (var (race, otherSex) in HairPortPlan.SameGenderRaces(at.Race).Select(r => (r, false))
                                             .Concat(HairPortPlan.OtherSexRaces(at.Race).Select(r => (r, true))))
        {
            string target = HairPortPlan.HairPath(race, at.Id);
            var ports = record.Ports.Where(e => e.TargetGamePath.Equals(target, StringComparison.OrdinalIgnoreCase)
                                                && e.SourceGamePath.Equals(sourceGamePath, StringComparison.OrdinalIgnoreCase))
                              .ToList();
            // Another hairstyle's port of the race where this one is published: porting this one replaces it.
            var elsewhere = serving == null ? null
                : record.Ports.FirstOrDefault(e => e.TargetGamePath.Equals(target, StringComparison.OrdinalIgnoreCase)
                                                   && !SamePath(e.SourceGamePath, sourceGamePath)
                                                   && serving.Any(o => HairPortPlan.Same(o, e.Owner)));
            bool both = offersEars && HairPortBaker.HasEars(race);
            var ported = ports.Count == 0 ? State.Open : ports.Any(isStale) ? State.Stale : State.Ported;
            var lines = both ? HairEarsSwitch.LinesOf(owners, record, sourceGamePath, target) : HairLines.Plain;
            bool eared = lines.HasFlag(HairLines.Ears);
            var state = authored.Contains(race) ? State.Covered
                      : ports.Count > 0 ? (lines.HasFlag(HairLines.Plain) ? ported : State.PortedOtherEars)
                      : otherSex && otherSexAuthored ? State.OtherSexAuthored
                      : !gameHas(race) ? State.NoStyle
                      : elsewhere != null ? State.PortedElsewhere
                      : State.Open;
            bool held = otherSex && ports.Count > 0 && state != State.Covered;
            bool ownSkeleton = held && ports.Any(e => owners.FirstOrDefault(o => HairPortPlan.Same(o, e.Owner)) is { } o
                && HairPortBuilder.AuthorTargetEst(o, defaults, e, race, at.Id,
                                                   HairPortBuilder.DefaultsPortEst(record.Ports, target)) != null);
            var row = new Row(race, state, otherSex, held && otherSexAuthored, ownSkeleton,
                              state == State.PortedElsewhere ? elsewhere!.SourceGamePath : null);
            rows.Add(row);
            if (!both) continue;
            bool none = gameHasEars?.Invoke(race) == false;
            rows.Add(row with
            {
                Ears = true,
                // What stops or covers the plain line does this one too; else the ears decide.
                State = state is State.Covered or State.OtherSexAuthored or State.NoStyle ? state
                      : eared ? ported
                      : none ? State.NoEars
                      : ports.Count > 0 ? State.PortedOtherEars
                      : state,
                PortedFrom = none ? null : row.PortedFrom,
            });
        }
        return rows;
    }

    private static bool SamePath(string a, string b)
        => string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a row can be ticked: open or out of date, and not a port across the sexes the mod has since
    /// answered itself (which is left as it is; Remove ports still takes it out).</summary>
    internal static bool CanTick(Row r) => !r.OwnVersion && !r.OwnSkeleton && r.State is State.Open or State.Stale
                                                                                 or State.PortedElsewhere or State.PortedOtherEars;

    /// <summary>The line of its race a row is.</summary>
    internal static HairLines LineOf(Row r) => r.Ears ? HairLines.Ears : HairLines.Plain;

    /// <summary>The races ticked on opening, each with which of its lines: every one there is something to do for — of the
    /// other sex, and with ears, only an out-of-date port the user made there before. Never one another hairstyle (#71) or
    /// only the race's other line has ported: that is the user's call.</summary>
    public static IReadOnlyDictionary<ushort, HairLines> DefaultTicks(IEnumerable<Row> rows)
        => rows.Where(r => CanTick(r) && (r.State == State.Stale || r.State == State.Open && !r.OtherSex && !r.Ears))
               .GroupBy(r => r.Race)
               .ToDictionary(g => g.Key, g => g.Aggregate(HairLines.None, (lines, r) => lines | LineOf(r)));

    /// <summary>A line's label: the race, and "with ears" on that line.</summary>
    internal static string Label(Row r)
    {
        string race = ModelRace.Describe($"{r.Race:D4}");
        return r.Ears ? string.Format(Strings.HairPort.WithEarsFmt, race) : race;
    }

    /// <summary>Why the last port asked for left a line's race out, or null — only under a line that was asked for.</summary>
    /// <param name="asked">What that port was asked to make: race to its lines.</param>
    internal static string? RefusalFor(Row r, IReadOnlyDictionary<ushort, string> refused, IReadOnlyDictionary<ushort, HairLines> asked)
        => refused.TryGetValue(r.Race, out var why) && asked.GetValueOrDefault(r.Race).HasFlag(LineOf(r)) ? why : null;

    /// <summary>The note under "Also for the other sex": the number is another style for that sex in the game.</summary>
    internal static string OtherSexNote(int id) => string.Format(Strings.HairPort.OtherSexNoteFmt, id);

    /// <summary>A row's state as the list says it, with why a port across the sexes is left as it is.</summary>
    internal static string StateText(Row r)
    {
        var s = Strings.HairPort;
        string text = r.State switch
        {
            State.Covered => s.RaceCovered,
            State.Ported => s.RacePorted,
            State.Stale => s.RaceStale,
            State.NoStyle => s.RaceNoStyle,
            State.OtherSexAuthored => s.RaceOtherSexAuthored,
            State.PortedElsewhere => string.Format(s.RacePortedFromFmt, StyleName(r.PortedFrom)),
            State.PortedOtherEars => r.Ears ? s.RacePortedWithoutEars : s.RacePortedWithEars,
            State.NoEars => s.RaceNoEars,
            _ => s.RaceOpen,
        };
        return r.OwnSkeleton ? $"{text} — {s.RaceOtherSexSkeleton}"
             : r.OwnVersion ? $"{text} — {s.RaceOtherSexAuthored}"
             : text;
    }

    /// <summary>A hairstyle's short name, <c>c0201h0108</c>, from its game path (the path itself when it isn't one).</summary>
    internal static string StyleName(string? gamePath)
        => gamePath != null && HairPortPlan.Parse(gamePath) is { } p ? $"c{p.Race:D4}h{p.Id:D4}" : gamePath ?? "";

    private string? openKey;
    private Task<(string Source, List<Row> Rows)>? reading;
    private List<Row>? rows;
    /// <summary>The author's hairstyle the open one stands for (<see cref="HairPortPlan.AuthorSource"/>): what is ported
    /// and undone. Set with <see cref="rows"/>.</summary>
    private string source = "";
    private string openFile = "";
    /// <summary>The ticked races, each with which of its lines; never <see cref="HairLines.None"/>.</summary>
    private readonly Dictionary<ushort, HairLines> ticked = [];
    /// <summary>A port or a removal in flight; <c>Removed</c> says which, for what the result line says.</summary>
    private Task<(HairPortBuilder.Plan Plan, HairPortWriter.Outcome Outcome, bool Removed)>? running;
    private CancellationTokenSource? cancel;
    private volatile string progress = "";
    private string result = "";
    private bool resultFailed;
    /// <summary>The result line holds ports made with something to look at in game.</summary>
    private bool resultWarn;
    private IReadOnlyDictionary<ushort, string> refused = new Dictionary<ushort, string>();
    /// <summary>What the last port was asked to make, which says whose line a refusal goes under.</summary>
    private IReadOnlyDictionary<ushort, HairLines> asked = new Dictionary<ushort, HairLines>();
    private PbdFile? pbd;

    /// <param name="modRoot">The open mod's folder.</param>
    /// <param name="modDir">Its folder name, as Penumbra knows it.</param>
    /// <param name="sourceGamePath">The open hairstyle's game path; a port of ours stands for the hairstyle it was made
    /// from.</param>
    /// <param name="afterChange">The mod's files changed: reload it in Penumbra and redraw. Framework thread.</param>
    /// <param name="openFile">The mod-relative file opened: which port of ours it is, when it is one.</param>
    public void Draw(string modRoot, string modDir, string sourceGamePath, string openFile, Action<string> afterChange)
    {
        var s = Strings.HairPort;
        this.openFile = openFile;
        string key = $"{modRoot}|{sourceGamePath}|{openFile}";
        if (key != openKey)
        {
            openKey = key;
            rows = null;
            result = "";
            refused = new Dictionary<ushort, string>();
            Read(modRoot, sourceGamePath);
        }
        Consume(modDir, afterChange, modRoot, sourceGamePath);
        if (reading is { IsCompleted: true } r)
        {
            reading = null;
            (source, rows) = r.IsCompletedSuccessfully ? r.Result : (sourceGamePath, []);
            ticked.Clear();
            foreach (var (race, lines) in DefaultTicks(rows)) ticked[race] = lines;
        }

        ImGui.TextUnformatted(s.Header.Split("###")[0]);
        ImGui.TextWrapped(s.Intro);
        ImGui.Spacing();
        if (rows == null) { ImGui.TextDisabled(s.Reading); return; }

        bool busy = running != null;
        using (ImRaii.Disabled(busy))
        {
            foreach (var row in rows.Where(r => !r.OtherSex)) DrawRow(row);
            // The other sex: always shown when there is one, so nothing ticked there is remade out of sight; nothing new
            // ticked for you.
            if (rows.Any(r => r.OtherSex))
            {
                ImGui.Separator();
                ImGui.TextUnformatted(s.OtherSex.Split("###")[0]);
                if (HairPortPlan.Parse(source) is { } at)
                    using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled)))
                        ImGui.TextWrapped(OtherSexNote(at.Id));
                foreach (var row in rows.Where(r => r.OtherSex)) DrawRow(row);
            }
        }

        ImGui.Spacing();
        if (busy)
        {
            ImGui.TextWrapped(progress);
            // Only a port can be stopped, and only before it writes; a removal is one short write.
            if (cancel != null && ImGui.Button(s.Cancel)) cancel.Cancel();
            return;
        }

        using (ImRaii.Disabled(ticked.Count == 0))
            if (ImGui.Button(s.Port, new Vector2(-1, 0))) Start(modRoot, modDir, source, afterChange);

        if (rows.Any(row => row.State is State.Ported or State.Stale))
            if (ProteusStyle.ArmedButton(s.Remove)) Remove(modRoot, source);

        if (result.Length > 0)
        {
            if (resultFailed) ImGui.TextColored(new Vector4(1f, 0.45f, 0.4f, 1f), result);
            else if (resultWarn)
                using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Warn))
                    ImGui.TextWrapped(result);
            else ImGui.TextWrapped(result);
        }
    }

    private void DrawRow(Row row)
    {
        var line = LineOf(row);
        var lines = ticked.GetValueOrDefault(row.Race);
        bool tick = lines.HasFlag(line);
        using (ImRaii.Disabled(!CanTick(row)))
            if (ImGui.Checkbox($"{Label(row)}###{row.Id}", ref tick))
            {
                lines = tick ? lines | line : lines & ~line;
                if (lines == HairLines.None) ticked.Remove(row.Race); else ticked[row.Race] = lines;
            }
        ImGui.SameLine();
        ImGui.TextDisabled(StateText(row));
        if (RefusalFor(row, refused, asked) is { } why)
            ImGui.TextColored(new Vector4(1f, 0.45f, 0.4f, 1f), $"    {why}");
    }

    private void Read(string modRoot, string sourceGamePath)
    {
        string file = openFile;
        reading = Task.Run(() => ReadRows(modRoot, sourceGamePath, file, readGameFile));
    }

    /// <summary>
    /// What the panel lists for a hairstyle of a mod: the author's hairstyle it stands for (a port of ours opened stands
    /// for the one it was made from — the rows, the port and the undo are that one's) and its rows. Reads the mod and the
    /// game; call from a worker. Shared with the test harness, so QA reads what the Studio shows.
    /// </summary>
    /// <param name="openFile">The mod-relative file opened, which tells ports of one target apart; null for the first
    /// port recorded.</param>
    internal static (string Source, List<Row> Rows) ReadRows(string modRoot, string sourceGamePath, string? openFile,
                                                             Func<string, byte[]?> readGame)
    {
        var owners = HairPortPlan.ReadOwners(modRoot) ?? [];
        var record = HairPortRecord.Read(modRoot);
        var author = HairPortPlan.AuthorSource(owners, record, sourceGamePath, openFile);
        var id = HairPortPlan.Parse(author)!.Value.Id;
        // The places a port of another hairstyle would be replaced in: Build's own (#71). A combining group or an
        // unreadable earless record keeps them (Build refuses then, the list stays as it reads); copies whose author's
        // file is gone are left out.
        var served = HairPortBuilder.Serving(modRoot, owners, author);
        bool earless = served.Owners.Select(o => served.SourceOf.GetValueOrDefault(o) ?? HairPortPlan.FileFor(o, author)!)
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .Any(rel => ReadMod(modRoot, rel) is { } b && !HairEars.DrawsEars(b));
        return (author, Rows(author, owners, record, race => readGame(HairPortPlan.HairPath(race, id)) != null,
                             OutOfDate(modRoot, owners, record, readGame), served.Owners, earless,
                             race => HairEars.GameHas(race, id, readGame)));
    }

    /// <summary>The Port button's bend: the ports of <paramref name="source"/> for the ticked races, by hand (no sharers
    /// dragged along). Reads only; call from a worker.</summary>
    /// <param name="ticks">Each race, and which of its lines. A line only ever adds to what the race has: with both, its
    /// port has the ears and the mod the switch for them.</param>
    internal static HairPortBuilder.Plan PlanByHand(string modRoot, string source, IReadOnlyDictionary<ushort, HairLines> ticks, PbdFile pbd,
                                                    Func<string, byte[]?> readGame, CancellationToken ct,
                                                    Action<int, int>? progress)
    {
        string Target(ushort race) => HairPortPlan.HairPath(race, HairPortPlan.Parse(source)?.Id ?? 0);
        var owners = HairPortPlan.ReadOwners(modRoot);
        var record = HairPortRecord.Read(modRoot);
        // What a race has can't be told from a file held for a moment: Build's own read may work, and would then replace it.
        // (A legacy folder has no owners to read either; Build says so.)
        if ((owners == null || record.Unreadable) && !PenumbraModMeta.IsLegacyFolder(modRoot))
        {
            string why = owners == null ? HairPortWriter.Unreadable : HairPortRecord.UnreadableMessage;
            return new HairPortBuilder.Plan([], ticks.Keys.ToDictionary(r => r, _ => why), new HashSet<ushort>(), Unreadable: true);
        }
        owners ??= [];
        var lines = ticks.ToDictionary(t => t.Key, t => t.Value | HairEarsSwitch.LinesOf(owners, record, source, Target(t.Key)));
        var plan = HairPortBuilder.Build(modRoot, source, ticks.Keys, pbd, readGame, withSharers: false, ct, progress,
                                         lines.ToDictionary(l => l.Key, l => l.Value.HasFlag(HairLines.Ears)));
        return plan with
        {
            Switches = [.. lines.Where(l => l.Value == HairLines.Both && HairPortBaker.HasEars(l.Key) && !plan.Refused.ContainsKey(l.Key))
                                .Select(l => Target(l.Key))],
        };
    }

    /// <summary>The Port button's save of a plan, remembered for the session as an automatic port's is (so the worn line
    /// and the list say its warnings again), and logged.</summary>
    internal static HairPortWriter.Outcome SaveByHand(string modRoot, HairPortBuilder.Plan plan, IPluginLog? log)
    {
        var outcome = HairPortWriter.Save(modRoot, plan.Writes, auto: false, plan.Switches);
        HairPortScan.RememberSaved(modRoot, outcome.SavedWrites, plan.Warnings);
        foreach (var w in outcome.SavedWrites)
            if (w.Stripped)
                log?.Information("hair port: {0} in {1} / {2} — its old port's carried skeleton taken out (another hairstyle "
                                 + "of the race loads its slot, or the mod gives the race a skeleton of its own)",
                                 w.TargetGamePath, w.Into.Group, w.Into.Option);
            else
                log?.Information("hair port: {0} → {1} in {2} / {3}, bent in {4} ms, skeleton entry {5}, carried from {6}, "
                                 + "{7} point(s) pushed out of the skull, worst {8:F1} mm{9:l}{10:l}",
                                 w.SourceGamePath, w.TargetGamePath, w.Into.Group, w.Into.Option, w.Millis, w.Est,
                                 w.SkeletonFrom, w.Pushed, w.PushWorst * 1000f,
                                 w.NoScalp ? ", no scalp to push against: a face model has no skin mesh" : "",
                                 w.Ears > 0 ? ", with the game's ears" : "");
        foreach (var (race, why) in plan.Refused) log?.Information("hair port: c{0:D4} not ported — {1}", race, why);
        if (outcome.Switch is { } ears)
            log?.Information("hair port: the ears' switch {0} — {1}", ears.Group, ears.Error ?? $"{ears.Added.Count} race(s) added");
        return outcome;
    }

    /// <summary>The Remove ports button: every port of <paramref name="source"/> taken out, not declined. Waits on the
    /// manifest lock a port on equip may hold; call from a worker.</summary>
    internal static HairPortWriter.Outcome RemoveByHand(string modRoot, string source)
        => HairPortWriter.Undo(modRoot, e => e.SourceGamePath.Equals(source, StringComparison.OrdinalIgnoreCase), decline: false);

    private void Start(string modRoot, string modDir, string sourceGamePath, Action<string> afterChange)
    {
        var targets = new Dictionary<ushort, HairLines>(ticked);
        asked = targets;
        cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        progress = string.Format(Strings.HairPort.PortingFmt, 0, targets.Count);
        result = "";
        string noPbd = HairPortWatcher.NoPbd;
        running = Task.Run(() =>
        {
            if (pbd == null && readGameFile(LiveCharacter.PbdGamePath) is { } bytes) pbd = new PbdFile(bytes);
            if (pbd == null)
                return (new HairPortBuilder.Plan([], new Dictionary<ushort, string>(), new HashSet<ushort>()),
                        new HairPortWriter.Outcome(false, noPbd, 0), false);
            var plan = PlanByHand(modRoot, sourceGamePath, targets, pbd, readGameFile, ct,
                                  (done, total) => progress = string.Format(Strings.HairPort.PortingFmt, done, total));
            // Nothing is written once cancelled: the bake is the slow part, the save is one step.
            ct.ThrowIfCancellationRequested();
            return (plan, SaveByHand(modRoot, plan, log), false);
        }, ct);
    }

    /// <summary>Take out every port of the open hairstyle, on a worker: the undo waits on the manifest lock a port on
    /// equip may hold.</summary>
    private void Remove(string modRoot, string sourceGamePath)
    {
        result = "";
        progress = Strings.HairPort.Working;
        running = Task.Run(() => (new HairPortBuilder.Plan([], new Dictionary<ushort, string>(), new HashSet<ushort>()),
                                  RemoveByHand(modRoot, sourceGamePath), true));
    }

    /// <summary>The line under the buttons for a finished port or removal — and whether it is a failure or a warning.
    /// Shared with the test harness, so QA reads the Studio's own words.</summary>
    internal static (string Text, bool Failed, bool Warn) ResultOf(HairPortBuilder.Plan plan, HairPortWriter.Outcome outcome,
                                                                   bool removed)
    {
        if (!outcome.Ok)
            return (removed ? outcome.Message : string.Format(Strings.HairPort.FailedFmt, outcome.Message), true, false);
        if (removed)
            // Partly done: what was left, and why, beside what was taken out.
            return (string.Format(Strings.HairPort.RemovedFmt, outcome.Count)
                    + (outcome.Message.Length > 0 ? " " + outcome.Message : ""), false, false);
        // The switch for the ears, when the port gave the mod one: where to find it. Or that it couldn't be written, which
        // leaves the ports as they are.
        string switched = outcome.Switch is not { } ears ? ""
            : ears.Error is { } left ? HairEarsSwitch.Failed(left)
            : ears.Added.Count == 0 ? ""
            : string.Format(Strings.HairPort.EarsSwitchFmt, ears.Group) + (ears.MayBeOff ? " " + Strings.HairPort.EarsSwitchOff : "");
        bool switchFailed = outcome.Switch?.Error != null;
        // A strip is saved, but nothing was ported: its race is among the refusals, with why.
        if (outcome.SavedWrites.Count(w => !w.Stripped) is > 0 and var ported)
        {
            string text = string.Format(Strings.HairPort.DoneFmt, ported);
            // A port another hairstyle had made there was replaced: which race, and from which hairstyle (#71).
            var saved = outcome.SavedWrites.Where(w => !w.Stripped).Select(w => w.TargetGamePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (race, from) in (plan.Replaced ?? new Dictionary<ushort, string>()).OrderBy(r => r.Key))
                if (saved.Any(t => HairPortPlan.Parse(t)?.Race == race))
                    text += "\n" + string.Format(Strings.HairPort.ReplacedFmt, race, StyleName(from));
            if (switched.Length > 0) text += "\n" + switched;
            // Saved all the same, but worth a look in game: which race, and why.
            if (plan.Warnings is { Count: > 0 } warnings)
                return (text + "\n" + string.Join("\n", warnings.Select(w => $"c{w.Key:D4}: {w.Value}")), false, true);
            return (text, false, switchFailed);
        }
        return (switched.Length > 0 ? switched : Strings.HairPort.NothingToDo, false, switchFailed);
    }

    /// <summary>A finished run: say what it came to, reload the mod, and read the rows again.</summary>
    private void Consume(string modDir, Action<string> afterChange, string modRoot, string sourceGamePath)
    {
        if (running is not { IsCompleted: true } task) return;
        running = null;
        cancel?.Dispose();
        cancel = null;
        resultFailed = false;
        resultWarn = false;
        if (task.IsCanceled || task.Exception?.InnerException is OperationCanceledException)
        {
            result = Strings.HairPort.Cancelled;
            return;
        }
        if (task.IsFaulted)
        {
            log.Error(task.Exception!, "hair port: porting in the Studio failed");
            result = string.Format(Strings.HairPort.FailedFmt, task.Exception!.InnerException?.Message);
            resultFailed = true;
            return;
        }

        var (plan, outcome, removed) = task.Result;
        refused = plan.Refused;
        (result, resultFailed, resultWarn) = ResultOf(plan, outcome, removed);
        if (outcome.Changed) afterChange(modDir);
        Read(modRoot, sourceGamePath);
    }

    /// <summary>Which of the mod's ports Studio lists as out of date: the builder's own test, on the files as they are —
    /// the game's table of hairstyle skeletons read once for all of them.</summary>
    internal static Func<HairPortRecord.Entry, bool> OutOfDate(string modRoot, IReadOnlyList<HairPortPlan.Owner> owners,
                                                               HairPortRecord record, Func<string, byte[]?> readGame)
    {
        var table = HairSkeletonTable.Lazy(readGame);
        return e => ReadMod(modRoot, e.SourceFile) is { } b
                    && HairPortBuilder.IsOutOfDate(modRoot, e, b, owners, record.Ports, readGame, table);
    }

    private static byte[]? ReadMod(string modRoot, string rel)
    {
        try { return File.ReadAllBytes(Path.Combine(modRoot, rel.Replace('/', Path.DirectorySeparatorChar))); }
        catch (Exception) { return null; }
    }
}
