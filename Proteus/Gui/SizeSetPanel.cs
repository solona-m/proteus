using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Proteus.Interop;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>
/// The Body size tool's "every size for other bodies": the author ticks bodies, and the open mod gets every size of
/// each — see <see cref="SizeSetRefit"/>. The same thing the mod packer's <c>--refit-to</c> does at pack time, for a mod
/// already installed.
/// <para/>
/// The work runs on a worker; this only starts it, shows how far it has got, and tells Penumbra once it is done.
/// </summary>
/// <param name="readGameFile">Reads a game path from the game's own data — the game's models a mod ships are not the
/// author's pieces (see <see cref="SizeSetRefit.PiecesOf"/>). Called from workers.</param>
internal sealed class SizeSetPanel(PenumbraBridge penumbra, UVRemapService uvRemap, Func<string, byte[]?> readGameFile,
                                   Configuration config, IPluginLog log)
{
    /// <summary>
    /// The installed body mods, re-read (only where they changed) on opening and at the start of every run. The automatic
    /// refit's own once the plugin hands it over (<see cref="UseBodyIndex"/>): it is kept current as mods change, so a
    /// look here costs a directory listing per mod, where an index of its own parsed every manifest a second time and
    /// held a second copy of every body.
    /// </summary>
    private BodyModIndex index = new();

    /// <summary>Share an index kept elsewhere. Before any run starts.</summary>
    internal void UseBodyIndex(BodyModIndex shared) => index = shared;

    /// <summary>
    /// The bodies installed, as the last look found them — the known ones and every other body mod
    /// (<see cref="SupportedBodies.InstalledList"/>); null until one has come back. Looked for each time the section is
    /// opened or come back to — a directory listing per mod, too much for every frame — so a body installed with the section
    /// open shows once it is closed and opened again. A body not installed is not listed; a tick kept for it waits until it is.
    /// </summary>
    private IReadOnlyList<SupportedBodies.Listed>? listed;
    /// <summary>The body mods that look read, for working out which listed bodies fit the open mod's pieces.</summary>
    private IReadOnlyList<BodyModIndex.Entry> scannedBodies = [];
    private Task<(IReadOnlyList<SupportedBodies.Listed> Listed, IReadOnlyList<BodyModIndex.Entry> Entries,
                  List<(string Dir, string Name)> Bodies)>? scanning;
    private bool wasOpen;
    private int lastDrawn;

    /// <summary>The installed body mods, as the last look found them: what "Made on" offers.</summary>
    private List<(string Dir, string Name)> bodyMods = [];
    private readonly SizeSetMadeOn madeOn = new();

    /// <summary>
    /// The open mod's pieces, and the mod they were read for; null until read. Only their races' bodies are offered,
    /// and the men's again "for men" when it has women's chest or legs pieces to cross (<see cref="SizeSetRefit.Offered"/>):
    /// ticked apart, so a tick on TBSE kept from a men's mod never writes men's versions into a women's one.
    /// </summary>
    private List<SizeSetRefit.Piece>? pieces;
    private string? piecesFor;
    private Task<(List<SizeSetRefit.Piece>, IReadOnlyList<SizeSetRefit.Piece>, SizeSetRefit.OfferBasis)>? readingPieces;
    /// <summary>Why the open mod's pieces could not be read when another program holds its meta.json, and when that was
    /// found: read again after <see cref="ScanRetryMs"/>. Null otherwise.</summary>
    private string? piecesHeld;
    private long piecesHeldAt;
    /// <summary>The open mod's shoes and gloves "Include shoes and gloves" leaves out; none while it is ticked.</summary>
    private IReadOnlyList<SizeSetRefit.Piece> endsLeftOut = [];

    /// <summary>When the last look was started, and how soon one that came back with nothing is tried again.</summary>
    private long scanTriedAt;
    private const long ScanRetryMs = 3000;

    private bool remake;
    private Task<SizeSetLaunch.Outcome>? running;
    private CancellationTokenSource? cancel;

    /// <summary>The mod being worked on, and what the worker last said it was doing.</summary>
    private string? runningFor;
    private volatile string progress = "";
    /// <summary>Said by the run when it wrote files but Penumbra was not asked to reload the mod.</summary>
    private volatile string? notReloaded;

    /// <summary>What the last run in this mod came to, shown until another mod is opened.</summary>
    private string? resultFor;
    private string result = "";
    private bool resultFailed;
    private IReadOnlyList<string> notes = [];
    private IReadOnlyList<string> warnings = [];

    /// <param name="modRoot">The open mod's folder.</param>
    /// <param name="modDir">Its folder name, as Penumbra knows it.</param>
    /// <param name="afterChange">The mod's files changed: reload it in Penumbra and redraw. Framework thread.</param>
    /// <param name="beforeRun">Asked as a run is started: the Studio saves its waiting brush edit first. False, and the run
    /// does not start.</param>
    public void Draw(string modRoot, string modDir, Func<bool> beforeRun, Action<string> afterChange)
    {
        var s = Strings.SizeSet;
        Consume();

        bool open = ImGui.CollapsingHeader(s.Header, ImGuiTreeNodeFlags.DefaultOpen);
        int frame = ImGui.GetFrameCount();
        bool opened = BodySizeLayout.JustOpened(open, wasOpen, lastDrawn, frame);
        lastDrawn = frame;
        // On opening, or coming back to the tool; and again while there is still no answer — Penumbra not ready yet, or a look that failed — so the
        // bodies are not left unchoosable until the section is closed and opened again.
        if (open && (opened || (listed == null && Environment.TickCount64 - scanTriedAt > ScanRetryMs))) Scan();
        wasOpen = open;
        if (!open) return;
        if (scanning is { IsCompleted: true } scan)
        {
            scanning = null;
            if (scan.IsCompletedSuccessfully)
            {
                (listed, scannedBodies, bodyMods) = scan.Result;
                madeOn.Prune(bodyMods.Select(b => b.Dir));
                Reoffer();
            }
            else log.Warning(scan.Exception!, "[Proteus] size set: reading the body mods failed");
        }

        madeOn.Open(modDir);
        ReadPieces(modRoot, modDir);
        ImGui.TextWrapped(s.Intro);
        ImGui.Spacing();
        if (piecesHeld != null) ImGui.TextWrapped(piecesHeld);
        else if (listed == null || pieces == null) ImGui.TextDisabled(Strings.AutoRefit.FindingBodies);
        else if (pieces.Count == 0)
        {
            // A mod of shoes alone has models: it says what leaves them out instead, and loudly, as nothing else here can run.
            if (endsLeftOut.Count > 0) DrawEndsLeftOut(ProteusStyle.Warn);
            else ImGui.TextDisabled(s.NoPieces);
        }
        // No body installed at all, or none of those installed fits this mod's races and slots: said apart.
        else if (listed.Count == 0) ImGui.TextDisabled(s.NoBodies);
        else if (offered.Count == 0) ImGui.TextDisabled(s.NoBodyFits);
        if (basis?.SharedUnreadable == true) ImGui.TextWrapped(s.ForWomenNoGameData);

        bool busy = running != null;
        using (ImRaii.Disabled(busy))
        {
            DrawMadeOn(modDir);
            bool shownAny = false, men = false, forMen = false, forWomen = false;
            foreach (var choice in Offered())
            {
                var (key, body, label, male, crosses, tip, from) = choice;
                // Men's bodies below a rule, when a unisex mod offers both; the men's versions of its women's pieces
                // below another, and the women's sizes of its men's shoes below the last.
                if ((male && !men) || (crosses && !forMen) || (choice.ForWomen && !forWomen))
                {
                    men |= male;
                    forMen |= crosses;
                    forWomen |= choice.ForWomen;
                    if (shownAny) ImGui.Separator();
                }
                shownAny = true;
                // Only installed bodies are listed. A tick kept for one not installed now is left in the settings, not
                // drawn and not run, and is back when the body is.
                bool ticked = config.SizeSetBodies.Contains(key);
                if (ImGui.Checkbox(label + "###sizeSet_" + key, ref ticked))
                {
                    if (ticked) config.SizeSetBodies.Add(key);
                    else config.SizeSetBodies.Remove(key);
                    config.Save();
                }
                if (from != null && ImGui.IsItemHovered())
                    ImGui.SetTooltip(string.Format(s.FromOptionsTipFmt, label, string.Join("\n", from)));
                else if (tip && ImGui.IsItemHovered())
                    ImGui.SetTooltip(string.Format(s.ForMenTipFmt, BodyLabel(body), s.MensGroup));
                else if (choice.ForWomen && ImGui.IsItemHovered())
                    ImGui.SetTooltip(string.Format(s.ForWomenTipFmt, BodyLabel(body),
                                                   string.Join(", ", (basis?.Shared ?? []).Select(p => p.Label))));
            }

            ImGui.Spacing();
            bool yas = config.SizeSetYas;
            if (ImGui.Checkbox(s.Yas, ref yas))
            {
                config.SizeSetYas = yas;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.YasTip);

            bool ends = config.SizeSetEnds;
            if (ImGui.Checkbox(s.Ends, ref ends))
            {
                config.SizeSetEnds = ends;
                config.Save();
                // The bodies offered come from the pieces, and a mod of shoes alone has none without them.
                piecesFor = null;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.EndsTip);
            if (pieces is { Count: > 0 } && !config.SizeSetEnds) DrawEndsLeftOut(null);

            bool piercings = config.SizeSetPiercings;
            if (ImGui.Checkbox(s.Piercings, ref piercings))
            {
                config.SizeSetPiercings = piercings;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.PiercingsTip);

            bool pubes = config.SizeSetPubes;
            if (ImGui.Checkbox(s.Pubes, ref pubes))
            {
                config.SizeSetPubes = pubes;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.PubesTip);

            bool keepSkin = config.SizeSetKeepHiddenSkin;
            if (ImGui.Checkbox(s.KeepHiddenSkin, ref keepSkin))
            {
                config.SizeSetKeepHiddenSkin = keepSkin;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.KeepHiddenSkinTip);
            ImGui.Checkbox(s.Remake, ref remake);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.RemakeTip);
        }

        ImGui.Spacing();
        // Only what is offered: a tick on TBSE kept from a men's mod does nothing in a women's one, whose men's
        // versions are ticked apart ("tbse@women"), as are the women's sizes of a men's shoe ("rue@men").
        var keys = KeysToRun(Offered(), config.SizeSetBodies);
        if (busy)
        {
            ImGui.TextWrapped(progress);
            if (ImGui.Button(s.Cancel)) cancel?.Cancel();
            return;
        }

        using (ImRaii.Disabled(keys.Count == 0))
        {
            if (ImGui.Button(s.Run, new System.Numerics.Vector2(-1, 0)) && beforeRun()) Start(modRoot, modDir, keys, afterChange);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(keys.Count == 0 ? s.PickBody : s.RunTip);

        if (resultFor != modDir || result.Length == 0) return;
        if (resultFailed) ImGui.TextColored(ProteusStyle.Bad, result);
        else ImGui.TextWrapped(result);
        if (notes.Count > 0)
        {
            ImGui.TextDisabled(s.LeftOut);
            foreach (string note in notes) ImGui.BulletText(note);
        }
        if (warnings.Count == 0) return;
        using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Warn))
        {
            ImGui.TextUnformatted(s.CheckInGame);
            foreach (string warning in warnings) ImGui.BulletText(warning);
        }
    }

    /// <summary>"Made on": find it automatically, or the body mod the author says it was made on; and below it that body's
    /// size, where it has any by name that this mod's pieces can use.</summary>
    private void DrawMadeOn(string modDir)
    {
        var s = Strings.SizeSet;
        var choices = SizeSetMadeOn.Choices(bodyMods, modDir);
        string shown = madeOn.Dir is { } dir ? choices.FirstOrDefault(c => c.Dir == dir).Name ?? dir : s.MadeOnAuto;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.6f);
        using (var combo = ImRaii.Combo(s.MadeOn, shown))
        {
            if (combo)
            {
                if (ImGui.Selectable(s.MadeOnAuto + "###sizeSetMadeOnAuto", madeOn.Dir == null)) ChooseMadeOn(null);
                foreach (var (choice, name) in choices)
                    if (ImGui.Selectable(name + "###sizeSetMadeOn_" + choice, madeOn.Dir == choice)) ChooseMadeOn(choice);
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.MadeOnTip);
        if (madeOn.Sizes.Count == 0) return;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.6f);
        using (var combo = ImRaii.Combo(s.MadeOnSize, madeOn.Size ?? s.MadeOnSizeNames))
        {
            if (combo)
            {
                if (ImGui.Selectable(s.MadeOnSizeNames + "###sizeSetMadeOnSizeNames", madeOn.Size == null)) madeOn.ChooseSize(null);
                foreach (string size in madeOn.Sizes)
                    if (ImGui.Selectable(size + "###sizeSetMadeOnSize_" + size, madeOn.Size == size)) madeOn.ChooseSize(size);
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.MadeOnSizeTip);
    }

    private void ChooseMadeOn(string? dir)
    {
        madeOn.Choose(dir);
        OfferSizes();
    }

    /// <summary>The chosen body's sizes for the open mod, worked out when either changes. While the mod's pieces are being
    /// read nothing is known of them, and a size chosen stays.</summary>
    private void OfferSizes()
    {
        if (basis == null) return;
        var body = scannedBodies.FirstOrDefault(b => string.Equals(b.Dir, madeOn.Dir, StringComparison.OrdinalIgnoreCase));
        madeOn.OfferSizes(body == null ? [] : SizeSetRefit.MadeOnSizes(body, basis));
    }

    /// <summary>A body as the table names it ("TBSE"), not as its row does ("TBSE (for men)").</summary>
    private static string BodyLabel(string body) => SupportedBodies.Choices.First(c => c.Key == body).Label;

    /// <summary>The shoes and gloves "Include shoes and gloves" leaves out, named, and how to include them; nothing for none.</summary>
    /// <param name="color">Null for the disabled text's.</param>
    private void DrawEndsLeftOut(System.Numerics.Vector4? color)
    {
        if (endsLeftOut.Count == 0) return;
        using (ImRaii.PushColor(ImGuiCol.Text, color is { } c ? ImGui.GetColorU32(c) : ImGui.GetColorU32(ImGuiCol.TextDisabled)))
            ImGui.TextWrapped(string.Format(Strings.SizeSet.EndsLeftOutFmt, string.Join(", ", endsLeftOut.Select(p => p.Label))));
    }

    /// <summary>The keys a run goes through: those offered (every one installed) that are ticked, in the offered order. A
    /// tick for a body not offered is kept in the settings and simply not run.</summary>
    internal static List<string> KeysToRun(IReadOnlyList<SizeSetRefit.Choice> offered, IReadOnlyCollection<string> ticked)
        => offered.Where(c => ticked.Contains(c.Key)).Select(c => c.Key).ToList();

    /// <summary>The bodies for the open mod's pieces; none until they are read.</summary>
    private IReadOnlyList<SizeSetRefit.Choice> Offered() => pieces == null ? [] : offered;

    /// <summary>What is offered for the open mod: its pieces' <see cref="basis"/> against the bodies <see cref="listed"/>,
    /// worked out again only when either comes back (<see cref="Reoffer"/>), never per frame.</summary>
    private IReadOnlyList<SizeSetRefit.Choice> offered = [];

    /// <summary>What the open mod's pieces need (read with them: it reads the author's men's models' files).</summary>
    private SizeSetRefit.OfferBasis? basis;

    /// <summary>Of <see cref="basis"/> and <see cref="listed"/>, what the open mod is offered; the open mod itself never.</summary>
    private void Reoffer()
    {
        offered = basis != null && listed != null
            ? SizeSetRefit.Offered(basis, listed, excludeDir: piecesFor, installed: scannedBodies)
            : [];
        OfferSizes();
    }

    /// <summary>Read the open mod's pieces on a worker, once per mod: its manifest, which can be large.</summary>
    private void ReadPieces(string modRoot, string modDir)
    {
        if (readingPieces is { IsCompleted: true } done)
        {
            readingPieces = null;
            piecesHeld = (done.Exception?.InnerException as PenumbraModMeta.ManifestInUseException)?.Message;
            piecesHeldAt = Environment.TickCount64;
            if (done.IsCompletedSuccessfully) (pieces, endsLeftOut, basis) = done.Result;
            else
            {
                log.Warning(done.Exception!, "[Proteus] size set: reading {0}'s pieces failed", piecesFor ?? "");
                (pieces, endsLeftOut, basis) = ([], [], null);
            }
            Reoffer();
        }
        bool again = piecesHeld != null && Environment.TickCount64 - piecesHeldAt > ScanRetryMs;
        if ((piecesFor == modDir && !again) || readingPieces != null) return;
        // The message stays up while the same mod is read again.
        if (piecesFor != modDir) piecesHeld = null;
        piecesFor = modDir;
        (pieces, endsLeftOut, basis, offered) = (null, [], null, []);
        bool ends = config.SizeSetEnds;
        // Read once with shoes and gloves, so those the box leaves out can be named.
        readingPieces = Task.Run(() =>
        {
            var (kept, leftOut, _) = SizeSetRefit.ReadPieces(modRoot, readGameFile, ends);
            return (kept, leftOut, SizeSetRefit.Basis(kept, modRoot, readGameFile));
        });
    }

    /// <summary>
    /// Find which bodies are installed, on a worker: the known ones and every other body mod, with the sizes each would
    /// get (<see cref="SupportedBodies.InstalledList"/>). Framework thread: Penumbra's mod list is asked for here.
    /// </summary>
    private void Scan()
    {
        if (scanning != null) return;
        scanTriedAt = Environment.TickCount64;
        if (penumbra.GetAllMods() is not { } mods || penumbra.GetModDirectory() is not { } modsRoot) return;
        scanning = Task.Run(() =>
        {
            var bodies = index.RefreshState(mods, modsRoot).List;
            foreach (var (dir, label) in DerivedBodies.NamedLikeKnown(bodies))
                log.Information("[Proteus] size set: {0} is named like {1}, so it is taken as {1}, not as a body of its own",
                                dir, label);
            return (SupportedBodies.InstalledList(bodies), bodies, bodies.Select(b => (b.Dir, b.Name)).ToList());
        });
    }

    /// <summary>Whether a run is writing into this mod now. One that ended but is not taken up yet does not count.</summary>
    internal bool RunningOn(string? modDir) => modDir != null && running is { IsCompleted: false } && runningFor == modDir;

    /// <param name="afterChange">Told on the framework thread once the run ends, however it ends, if it wrote anything —
    /// see below.</param>
    private void Start(string modRoot, string modDir, List<string> keys, Action<string> afterChange)
    {
        // Penumbra's mod list is IPC: asked here, on the framework thread, and handed to the worker.
        if (penumbra.GetAllMods() is not { } mods || penumbra.GetModDirectory() is not { } modsRoot) return;

        var prepared = SizeSetLaunch.Prepare(mods, modsRoot, penumbra.ResolvePlayerPaths, modRoot, keys, config.SizeSetYas,
                                             remake, config.SizeSetEnds, config.SizeSetPiercings,
                                             config.SizeSetKeepHiddenSkin, madeOn.Dir,
                                             SizeSetLaunch.RetiredBrushFolder(Plugin.PluginInterface.ConfigDirectory.FullName, modRoot),
                                             readGameFile, log, pubes: config.SizeSetPubes, madeOnSize: madeOn.Size);
        cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        runningFor = modDir;
        progress = Strings.AutoRefit.FindingBodies;
        resultFor = null;
        notReloaded = null;
        // Penumbra is told from the worker as the run ends — stopped, failed or done. Not left to the panel: it is only
        // drawn while the Body size tool is open on a model, so a run that finished with the Studio closed or another tool
        // chosen left Penumbra on the old manifest, and one that threw after its first save never told it at all.
        // Not told of a run that wrote nothing, nor while meta.json is held: a reload that cannot read it can lose the mod
        // from Penumbra's list (#173). Posted and forgotten.
        running = SizeSetLaunch.Start(prepared, index, uvRemap, log, p => progress = p, () => afterChange(modDir),
                                      why => notReloaded = why,
                                      a => _ = Plugin.Framework.RunOnFrameworkThread(() =>
                                      {
                                          try { a(); }
                                          catch (Exception e) { log.Warning(e, "[Proteus] size set: could not reload {0}", modDir); }
                                      }), ct);
    }

    /// <summary>A finished run: keep what it came to for the panel. Penumbra was told by the run itself.</summary>
    private void Consume()
    {
        if (running is not { IsCompleted: true } task) return;
        running = null;
        cancel?.Dispose();
        cancel = null;
        string dir = runningFor!;
        resultFor = dir;
        notes = [];
        // A run that finished has it among its own warnings.
        warnings = notReloaded is { } why ? [why] : [];
        resultFailed = false;

        if (task.IsCanceled || task.Exception?.InnerException is OperationCanceledException)
        {
            result = Strings.SizeSet.Cancelled;
            return;
        }
        if (task.IsFaulted)
        {
            log.Error(task.Exception!, "[Proteus] size set failed");
            result = string.Format(Strings.SizeSet.FailedFmt, task.Exception!.InnerException?.Message);
            resultFailed = true;
            return;
        }

        var r = task.Result.Result;
        notes = r.Notes;
        warnings = r.Warnings ?? [];
        result = SizeSetRefit.ResultLine(r);
        log.Information("[Proteus] size set: {0} sizes added to {1}; {2} left out", r.Made, dir, r.Notes.Count);
    }
}
