using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Dalamud.Plugin.Services;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>
/// A men's chest or legs model that is the women's one under the men's name, with a women's body chosen under "Made on".
/// Denim and Lace gives Midlander men its women's jeans that way: nothing in the file says which body it was made on, and
/// Bibo+, the right answer, has no men's legs to read it on. Its men's sizes are made from the women's model beside it in
/// the same option, by the job that makes any women's piece's men's version (<see cref="CrossSexRefitJob"/>), and saved in
/// the men's piece's own group.
/// <para/>
/// Only behind a gate: the men's model must be the women's shape (<see cref="TwinLikeness"/>). A men's design of its own
/// that can't be read is never replaced by the women's.
/// </summary>
internal static partial class SizeSetRefit
{
    /// <summary>
    /// How much of a men's model and the women's model beside it must be the same points, both ways, for the men's to be
    /// the women's under another name. Denim and Lace's jeans 95.9%; Belts and Bullets', a men's design of its own, 0%.
    /// </summary>
    internal const double TwinLikeness = 0.90;

    /// <summary>Whether the request needs the other sex's wearer's inputs (<see cref="AcrossInputs"/>): a known body is
    /// ticked "for men" or "for women", or a men's body is while "Made on" is set (<see cref="CrossesByMadeOn"/> may then
    /// cross) — one without a table too, which no list knows. One rule for the Studio, the harness and the CLI.</summary>
    internal static bool NeedsAcross(IReadOnlyList<string> keys, string? madeOn)
        => keys.Select(SizeSetKey.Parse).Any(k => k.Kind != SizeSetKeyKind.Own
            ? k.IsKnown
            : madeOn != null && (DerivedBodies.IsKey(k.Body) ? DerivedBodies.RaceOf(k.Body)
                                 : SupportedBodies.Of(k.Body, "_top", false)?.Race) == $"{CrossSexRefit.Men:D4}");

    /// <summary>
    /// Whether a piece none of whose sizes could be read is sized from its women's model: a men's chest or legs, and a
    /// "Made on" body that has women's models for that part and no men's.
    /// </summary>
    internal static bool CrossesByMadeOn(Piece piece, BodySizeCatalog? madeOn)
        => madeOn != null && piece.Slot is "_top" or "_dwn" && piece.Race == $"{CrossSexRefit.Men:D4}"
           && madeOn!.For(piece.Slot, piece.Race).Count == 0
           && madeOn.For(piece.Slot, $"{CrossSexRefit.Women:D4}").Count > 0;

    /// <summary>Why an option of a men's piece has no women's model to be made from.</summary>
    internal enum TwinFit
    {
        /// <summary>It has one: the men's is a copy of it.</summary>
        Same,
        /// <summary>None beside it.</summary>
        None,
        /// <summary>The men's is a design of its own.</summary>
        OtherShape,
        /// <summary>One of the two can't be read as a model: nothing says whether they are alike.</summary>
        Unreadable,
    }

    /// <summary>
    /// The women's model beside one of a men's piece's models: the one the same option gives, else the mod's default
    /// files — and whether the men's is a copy of it (<see cref="TwinLikeness"/>).
    /// </summary>
    /// <param name="positions">A mod file's vertex positions; null when it can't be read.</param>
    internal static (TwinFit Fit, string? File, double Likeness) TwinOf(
        Piece piece, string? option, string file, IReadOnlyList<PenumbraModMeta.Redirect> redirects,
        Func<string, float[]?> positions)
    {
        string womens = RacialModelBake.WithRace(piece.GamePath, CrossSexRefit.Women);
        string? twin = piece.Group != null && option != null ? ResolveOptionFile(redirects, womens, piece.Group, option) : null;
        twin ??= redirects.FirstOrDefault(r => r.Source.Length == 0
                                               && string.Equals(r.GamePath, womens, StringComparison.OrdinalIgnoreCase)).File;
        if (twin == null) return (TwinFit.None, null, 0);
        if (positions(file) is not { } mens || positions(twin) is not { } hers) return (TwinFit.Unreadable, twin, 0);
        double likeness = GameModelCopy.Likeness(mens, hers);
        return (likeness >= TwinLikeness ? TwinFit.Same : TwinFit.OtherShape, twin, likeness);
    }

    /// <summary>What is said of a men's piece with no women's model to be made from, and its code. Files that can't be read
    /// are no reason to doubt the body chosen: said and coded as anywhere else.</summary>
    internal static (string Note, string Code) NoTwinNote(string piece, string madeOnName, IReadOnlyCollection<TwinFit> fits)
        => fits.Contains(TwinFit.OtherShape) ? (string.Format(Strings.SizeSet.MadeOnOtherShapeFmt, piece, madeOnName), Codes.NotMadeOn)
         : fits.Contains(TwinFit.Unreadable) ? (string.Format(Strings.SizeSet.UnreadableFmt, piece), Codes.Unreadable)
         : (string.Format(Strings.SizeSet.MadeOnNoTwinFmt, piece, madeOnName), Codes.NotMadeOn);

    /// <summary>
    /// The women's model the men's piece is made from in the option its outfit's lead was cut from: only one that passed
    /// the gate (<see cref="TwinOf"/>), found by the men's file the option gives — options sharing a file are listed once.
    /// Null when the option gives the piece nothing, or a men's design of its own, never replaced by the women's.
    /// </summary>
    internal static string? LeadTwin(IReadOnlyList<PenumbraModMeta.Redirect> redirects, Piece piece, string group,
                                     string leadOption, IReadOnlyDictionary<string, string> twinOfFile)
        => ResolveOptionFile(redirects, piece.GamePath, group, leadOption) is { } file
           && twinOfFile.TryGetValue(RefitCore.Normal(file), out var twin) ? twin : null;

    /// <summary>
    /// The option names a women's model goes by (<see cref="NamesGiving"/>): of those giving it, and of those whose men's
    /// it stands for — one in the mod's default files stands for every men's size that is a copy of it.
    /// </summary>
    internal static IReadOnlyList<string> TwinNames(IReadOnlyList<PenumbraModMeta.Redirect> redirects, Piece mens, Piece womens,
                                                    IReadOnlyDictionary<string, string> twinOfFile, IReadOnlySet<string> ours,
                                                    string twin)
    {
        string want = RefitCore.Normal(twin);
        return NamesGiving(redirects, womens, ours, twin)
               .Concat(twinOfFile.Where(t => RefitCore.Normal(t.Value) == want)
                                 .SelectMany(t => NamesGiving(redirects, mens, ours, t.Key)))
               .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>One crossing tried: the made-for option, and what came of it.</summary>
    internal readonly record struct Attempt<T>(BodyOption MadeFor, T Result, bool Ok, double Coverage);

    /// <summary>
    /// The size as read first, being the garment's real shape; when it can't be saved, every other option of its build,
    /// and the one matching most of the men's body among those that can. None can: the size as read, with its refusal.
    /// </summary>
    internal static Attempt<T> BestBuild<T>(BodyOption read, Func<IReadOnlyList<BodyOption>> sameBuild,
                                            Func<BodyOption, Attempt<T>> cross)
    {
        var asRead = cross(read);
        if (asRead.Ok) return asRead;
        var better = sameBuild().Select(cross).Where(a => a.Ok).ToList();
        return better.Count == 0 ? asRead : better.MaxBy(a => a.Coverage);   // the first of equals
    }

    /// <summary>
    /// A men's piece made from the women's model beside it (see the file's summary). Every size of every ticked men's
    /// body, each saved in the piece's own group at its own path.
    /// </summary>
    private static int RunMadeOnCross(Request request, Piece piece, BodyModIndex.Entry madeOn, UVRemapService? uvRemap,
                                      IPluginLog log, Action<string> progress, RunLog runLog,
                                      Dictionary<string, AutoRefitDecisions.Pick?> readings,
                                      Dictionary<string, SourceReading> madeOnReadings,
                                      Dictionary<string, string> leadSources, CancellationToken ct)
    {
        string root = request.ModRoot, groupName = piece.Group ?? piece.GroupName;
        string sizeSlot = piece.FollowsChest ? "_top" : piece.Slot;
        void Note(string note) => log.Information("[Proteus] size set: {0} from the women's model: {1}", piece.Label, note);
        int None(string note, string code)
        {
            Note(note);
            runLog.Note(note, piece, SizeStatus.Skipped, code, groupName);
            return 0;
        }

        // ── the women's model of each option, where the men's is a copy of it ──
        var redirects = PenumbraModMeta.ReadAllRedirects(root);
        float[]? Positions(string file)
        {
            string path = BodySizeCatalog.ResolveCaseInsensitive(root, file);
            return ReadModel(path)?.Positions;
        }
        var twins = new List<(string? Option, string File)>();
        var twinOfFile = new Dictionary<string, string>(StringComparer.Ordinal);
        var fits = new List<TwinFit>();
        foreach (var (option, file) in piece.Options)
        {
            ct.ThrowIfCancellationRequested();
            var (fit, twin, likeness) = TwinOf(piece, option, file, redirects, Positions);
            fits.Add(fit);
            Note($"{option ?? file}: " + (fit == TwinFit.None ? "no women's model beside it"
                                          : $"{likeness:P1} the women's model beside it"
                                            + (fit == TwinFit.Same ? "" : fit == TwinFit.Unreadable ? ": not readable" : ": another shape")));
            if (fit != TwinFit.Same) continue;
            twins.Add((option, twin!));
            twinOfFile[RefitCore.Normal(file)] = twin!;
        }
        if (twins.Count == 0)
        {
            var (none, why) = NoTwinNote(piece.Label, madeOn.Name, fits);
            return None(none, why);
        }

        if (uvRemap == null || !uvRemap.MenMapsPresent())
        {
            uvRemap?.RequestMenMaps();
            return None(Strings.SizeSet.MenMapsMissing, Codes.MenMapsMissing);
        }
        if (request.ReadGameFile == null || request.Across is not { } inputs)
            return None(string.Format(Strings.SizeSet.UnreadableFmt, piece.Label), Codes.NoGameData);

        // ── read as the women's piece it is ──
        var womens = piece with
        {
            GamePath = RacialModelBake.WithRace(piece.GamePath, CrossSexRefit.Women),
            Race = $"{CrossSexRefit.Women:D4}",
            Options = twins,
        };
        var mods = request.Bodies.Select(b => (b.Dir, b.Catalog)).ToList();
        var sources = new Sources(request, womens, madeOn.Dir, mods, readings, madeOnReadings, Note, ct,
                                  file => TwinNames(redirects, piece, womens, twinOfFile, OurNames(root, piece.Group), file));
        if (sources.Primary is not { } primary)
        {
            var (unread, code) = UnreadableNote(piece.Label, request.MadeOn, sources.MadeOnName, sources.MadeOnMissing,
                                                sources.Fits, noneParsed: false);
            return None(unread, code);
        }
        var mens = new MensSources(request, inputs, womens, sources, redirects, log, Note);
        BodySizeMatch.NeedNear(sources.Choices.Count + 2 * request.Keys.Count);

        // The men's piece's own: its group, its path, its record — never the women's.
        using var group = new SizeGroup(request, runLog, piece);
        var skins = new Dictionary<string, Func<BodyOption, SameBuild.Skin?>>(StringComparer.OrdinalIgnoreCase);
        Func<BodyOption, SameBuild.Skin?> SkinsOf(BodyModIndex.Entry entry)
            => skins.TryGetValue(entry.Dir, out var of) ? of : skins[entry.Dir] = SameBuild.Reader(entry.Catalog, Note);

        foreach (string key in request.Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (!ForRace(key, sizeSlot, piece.Race, request.Bodies)) continue;
            var (body, target, missing) = BodyFor(key, sizeSlot, false, request.Bodies, null, runLog.Notes, piece.Label);
            if (missing != null)
                runLog.Add(piece, SizeStatus.Skipped, Codes.NotInstalled, missing, group.Name, body: key);
            if (body == null || target == null) continue;
            var men = OtherRaceRefit.OnlyRace(target.Catalog, CrossSexRefit.Men);
            foreach (var size in SupportedBodies.SizesFor(body, null))
            {
                ct.ThrowIfCancellationRequested();
                string option = SupportedBodies.OptionName(body, size);
                string leadKey = LeadKey(group.Name, piece.Race, option);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                void Out(SizeStatus status, string? code, string? reason, string? from = null, Measures? measures = null,
                         string? cutFrom = null)
                    => runLog.Add(piece, status, code, reason, group.Name, option, key, target.Dir, body.Yas, from: from,
                                  cutFrom: cutFrom, measures: measures,
                                  seconds: status == SizeStatus.Made ? clock.Elapsed.TotalSeconds : null);
                void Left(SizeStatus status, string code, string note)
                {
                    Note($"{option}: {note}");
                    runLog.Notes.Add(note);
                    Out(status, code, note);
                }

                if (group.AlreadyThere(option, request.Remake))
                {
                    Note($"\"{option}\" already there");
                    AlreadyOut(group, option, (code, why) => Out(SizeStatus.Skipped, code, why));
                    continue;
                }
                if (piece.FollowsChest && !group.Ours.Contains(option))
                {
                    Note($"no \"{option}\" of the chest's to join");
                    Out(SizeStatus.Skipped, Codes.NoChestOption, $"no \"{option}\" of the chest's to join");
                    continue;
                }
                string? rel = piece.FollowsChest ? size.LegsRel : size.Rel;
                if (rel == null)
                {
                    Note($"{option} has no legs of its own");
                    Out(SizeStatus.Skipped, Codes.NoOwnLegs, "no legs of its own: keeps the author's");
                    continue;
                }
                if (OptionByFile(men.For(piece.Slot), rel) is not { } onto)
                {
                    Left(SizeStatus.Skipped, Codes.NoSuchSize,
                         string.Format(Strings.SizeSet.NoSuchSizeFmt, piece.Label, option, target.Name));
                    continue;
                }

                // ── which of the author's sizes: the one the outfit's lead was cut from, else the nearest ──
                Ready? chosen = null;
                if (leadSources.TryGetValue(leadKey, out var leadOption))
                {
                    string? twin = LeadTwin(redirects, piece, group.Name, leadOption, twinOfFile);
                    chosen = twin != null ? mens.InFile(leadOption, twin) : null;
                    if (chosen == null)
                        Note($"{option}: not cut from \"{leadOption}\" as its lead piece was: "
                             + (twin == null ? "the men's model there is not the women's" : "it can't be made a men's")
                             + "; the nearest instead");
                }
                if (chosen != null) Note($"{option} from \"{leadOption}\", as the outfit's lead piece in that option was");
                else if (mens.Nearest(men.PathOf(onto), option) is { } nearest)
                {
                    chosen = nearest.Chosen;
                    Note(nearest.Why);
                }
                else
                {
                    Left(SizeStatus.Skipped, Codes.NoSourceMen, NoSourceNote(piece.Label, option, mens.WearerRefusal));
                    continue;
                }

                progress(string.Format(Strings.SizeSet.WorkingFmt, piece.Label, option));
                var c = chosen.Candidate;
                var read = c.Pick!.Option;
                var nude = size.NudeRel != null
                    ? NudeFor(men.For(piece.Slot), size, log)
                    : asked => SameBuild.NudeOf(asked, men.For(piece.Slot), SkinsOf(target));
                Attempt<CrossSexRefitJob.Result> Cross(BodyOption madeFor)
                {
                    ct.ThrowIfCancellationRequested();
                    var job = CrossSexRefitJob.Run(new CrossSexRefitJob.Inputs(
                        c.Bytes, womens.GamePath, CrossSexRefit.Men, c.Entry.Catalog with { Options = [madeFor] }, null, men,
                        o => RefitCore.Normal(o.Rel) == RefitCore.Normal(rel), chosen.Wearer, uvRemap, log,
                        CutHidden: !request.KeepHiddenSkin, CarryPiercings: request.Piercings, CarryPubes: request.Pubes,
                        Nude: nude));
                    var size = job.Sizes.FirstOrDefault();
                    var (ok, why, _) = Judge(piece.Label, option, job, size, chosen.SkeletonFrom);
                    Note($"{option} as made on {madeFor.Label}: " + (ok
                        ? $"{size!.Landed?.VertexCoverage:P1} matched on {size.Target.Label}, {size.Folds} folded"
                        : why));
                    return new Attempt<CrossSexRefitJob.Result>(madeFor, job, ok, size?.Landed?.VertexCoverage ?? 0);
                }
                var best = BestBuild(read, () => SameBuild.Of(read, c.Entry.Catalog.For(piece.Slot, womens.Race), SkinsOf(c.Entry)),
                                     Cross);
                var made = best.Result.Sizes.FirstOrDefault();
                var (save, refusal, said) = Judge(piece.Label, option, best.Result, made, chosen.SkeletonFrom);
                if (!save)
                {
                    Left(SizeStatus.Refused, Codes.RefusedMen, refusal!);
                    continue;
                }

                // Stopped while this size was made: it is not saved.
                ct.ThrowIfCancellationRequested();
                bool lead = !piece.FollowsChest && !leadSources.ContainsKey(leadKey);
                // The size that was read, whichever of its build matched: what a later run compares with.
                string from = RefitCore.LabelFrom(c.Entry.Name, [read.Label]);
                if (!group.Save(target.Dir, from,
                                [new BodyRetargetWriter.Refit(option, made!.Saved!.Model, made.Target.Label,
                                                              Materials: made.Saved.Materials)],
                                c.Option, runLog.Notes, sourceFilesWin: request.Remake && lead,
                                manipulations: VersionManipulations(best.Result.Route, best.Result.Est, piece.GamePath)))
                {
                    Out(SizeStatus.Failed, Codes.SaveFailed, runLog.Notes[^1]);
                    continue;
                }
                Out(SizeStatus.Made, null, null, from,
                    made.Plan is { } plan ? Measures.Of(plan, made.Folds, made.Landed?.VertexCoverage)
                                          : new Measures(made.Folds, null, null, null, null, null, null, made.Landed?.VertexCoverage),
                    c.Option);
                if (lead && c.Option != null) leadSources[leadKey] = c.Option;

                AddWarningOnce(runLog, string.Format(Strings.SizeSet.MadeOnFromWomensFmt, piece.Label, c.Entry.Name));
                runLog.Warnings.AddRange(said);
                if (!ReferenceEquals(best.MadeFor, read))
                    AddWarningOnce(runLog, string.Format(Strings.SizeSet.MadeOnSameBuildFmt, piece.Label, option,
                                                         best.MadeFor.Label, read.Label));
                if (c.OtherBody)
                    AddWarningOnce(runLog, string.Format(Strings.SizeSet.MadeOnOtherBodyFmt, piece.Label, c.Name, c.Entry.Name,
                                                         madeOn.Name));
                WarnForced(runLog, piece.Label, c);
                if (c.Trusted != null)
                    AddWarningOnce(runLog, TrustedWarning(piece.Label, madeOn.Name, c.Trusted));
            }
        }
        group.RestoreDefault();
        return group.Saved;
    }

    private static ModelParts? ReadModel(string path)
    {
        try
        {
            return File.Exists(path) ? ModelPartReader.Read(File.ReadAllBytes(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
