using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Dalamud.Plugin.Services;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>
/// The CLI's size set on a garment modded onto the wrists slot — a shoulder harness or sleeves on a bracelet — sized as the
/// chest or legs it covers (<see cref="Request.Accessories"/>). Built from the automatic refit's accessory steps: whether
/// it is a garment (<see cref="AccessoryCover"/>, here by the cover off the forearm), what it was made on (the chest or legs
/// piece in its own option, else the mod's only one), whether its cloth clears that body, and the refit itself
/// (<see cref="BodyRetarget.BuildPair"/>, <see cref="RefitCore.PlanAccessoryRefit"/>). A real bracelet is left as it is.
/// <para/>
/// Unlike the automatic refit, which knows one target and no source, the cover is measured on the source body — the one
/// the cloth was made against; a target of another shape could move it either way. Only a piece with no source is
/// measured on a stand-in (<see cref="AccessoryStandIn"/>), where it decides between "couldn't tell" and nothing to do.
/// <para/>
/// A jacket moved onto the wrists slot with no chest piece in its mod at all (Cyberfluff 2077 Bomber Jacket on the Acacia
/// Bracelet) takes the "Made on" body's chest as its source (<see cref="WristsMadeOnBody"/>), placed as a glove-slot
/// jacket is — its cover there at least <see cref="JacketCoverAtLeast"/>, then its option name, else --made-on-size — and
/// its hem rides onto each size's hips (<see cref="JacketHipsPair"/>). Sized here, not on the glove route, its cloth is
/// cleared of each new body, so a clip the author left in the bust is carried into no size.
/// </summary>
internal static partial class SizeSetRefit
{
    /// <summary>The body files an accessory's cover is measured on, each read once for the run: its parts and its rig.</summary>
    internal sealed class BodyFiles
    {
        private readonly Dictionary<string, (ModelParts? Parts, XivLiveMesh.SkinnedMesh? Skin)> files =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The body model at <paramref name="path"/> and its rig, read from the same bytes; nulls when unreadable.</summary>
        internal (ModelParts? Parts, XivLiveMesh.SkinnedMesh? Skin) Of(string path)
        {
            if (files.TryGetValue(path, out var known)) return known;
            (ModelParts?, XivLiveMesh.SkinnedMesh?) read = (null, null);
            try
            {
                if (File.Exists(path) && File.ReadAllBytes(path) is var bytes)
                    read = (ModelPartReader.Read(bytes), ModelSkinReader.Read(bytes, null, path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
            }
            return files[path] = read;
        }
    }

    /// <summary>What comes of a wrists piece's cover reading.</summary>
    internal enum AccessoryOutcome
    {
        /// <summary>Sized as the part it covers.</summary>
        Size,
        /// <summary>Covers too little off the forearm: jewellery.</summary>
        NotAGarment,
        /// <summary>Covers both chest and legs: left out.</summary>
        BothParts,
        /// <summary>Covers a part with nothing readable to take its body from.</summary>
        NoSource,
        /// <summary>Its cloth sits inside the body it would be cut from.</summary>
        OffBody,
    }

    /// <summary>
    /// Whether a wrists piece is sized, and as which part: one part covered by <see cref="AccessoryCover.SizeSetGarment"/>
    /// or more, with a source its cloth clears. The same threshold whatever its source: a chest or legs piece in its own
    /// option changes what it is cut from, never whether it is a garment.
    /// </summary>
    /// <param name="cover">The shares off the forearm (<see cref="AccessoryCover.ShareAboveForearm"/>).</param>
    /// <param name="source">What a part was made on, or null.</param>
    /// <param name="clears">Whether its cloth clears a source (<see cref="AccessoryCover.ClearsSource"/>).</param>
    internal static (AccessoryOutcome Outcome, string? Part) AccessoryVerdict(AccessoryCover.Cover cover,
                                                                               Func<string, AutoRefitDecisions.Pick?> source,
                                                                               Func<AutoRefitDecisions.Pick, bool> clears)
    {
        var covered = new[] { ("_top", cover.Chest), ("_dwn", cover.Legs) }
                      .Where(p => p.Item2 >= AccessoryCover.SizeSetGarment).Select(p => p.Item1).ToList();
        if (covered.Count == 0) return (AccessoryOutcome.NotAGarment, null);
        if (covered.Count > 1) return (AccessoryOutcome.BothParts, null);
        string part = covered[0];
        if (source(part) is not { } pick) return (AccessoryOutcome.NoSource, part);
        return clears(pick) ? (AccessoryOutcome.Size, part) : (AccessoryOutcome.OffBody, part);
    }

    /// <summary>
    /// The outfit's piece of <paramref name="part"/> an accessory with none in its own option is read by: the mod's only
    /// author piece of that slot and race, when its options give one file — the size set's "piece worn beneath". Null for
    /// none, for two or more, or for one with several files (which of the author's sizes it was made over is unknown).
    /// </summary>
    internal static SiblingPiece.Candidate? OutfitPiece(IReadOnlyList<Piece> pieces, Piece accessory, string part)
    {
        var same = pieces.Where(p => p.Slot == part && p.Race == accessory.Race).ToList();
        if (same.Count != 1) return null;
        var piece = same[0];
        if (piece.Options.Select(o => RefitCore.Normal(o.File)).Distinct(StringComparer.Ordinal).Count() != 1) return null;
        var (option, file) = piece.Options[0];
        return new SiblingPiece.Candidate(piece.GamePath, file, option == null ? "" : piece.Group + " / " + option);
    }

    /// <summary>
    /// What an accessory's part was made on: its pieces of that part in its own option (<paramref name="siblings"/>) when
    /// they read clearly and agree, else the outfit's only piece of it (<paramref name="outfit"/>, asked for only then).
    /// Null when neither reads clearly — the part then has no source.
    /// </summary>
    internal static AutoRefitDecisions.Pick? AccessorySource(IReadOnlyList<SiblingPiece.Candidate> siblings,
                                                             Func<SiblingPiece.Candidate?> outfit,
                                                             Func<SiblingPiece.Candidate, AutoRefitDecisions.Pick?> read,
                                                             string partName, Action<string> note)
    {
        var pick = siblings.Count > 0 ? SiblingPiece.Agree(siblings, read, note) : null;
        if (pick != null)
        {
            note($"its {partName} piece in the same option was made on {pick.Dir} / {pick.Option.Label} ({pick.Confidence})");
            return pick;
        }
        if (outfit() is not { } piece) return null;
        pick = SiblingPiece.Agree([piece], read, note);
        if (pick != null)
            note($"the outfit's {partName} piece {piece.GamePath} was made on {pick.Dir} / {pick.Option.Label} ({pick.Confidence})");
        return pick;
    }

    /// <summary>
    /// The body a part with no source is measured on, as the automatic refit measures with no size chosen
    /// (<see cref="AccessoryCover.MeasuredOn"/>): the first size of that part and race on the body the run prefers there
    /// (<see cref="Preferred"/>). Null when there is none — that part then covers nothing.
    /// </summary>
    internal static (string BodyName, string SizeLabel, string Path)? AccessoryStandIn(Request request, string part, string race)
    {
        if (request.Bodies.Count == 0) return null;
        string dir = Preferred(request, part, race, request.Bodies[0].Dir);
        var entry = request.Bodies.FirstOrDefault(b => string.Equals(b.Dir, dir, StringComparison.OrdinalIgnoreCase));
        if (entry == null || AccessoryCover.MeasuredOn(null, entry.Catalog.For(part, race)) is not { } option) return null;
        return (entry.Name, option.Label, entry.Catalog.PathOf(option));
    }

    private static int RunAccessoryPiece(Request request, Piece piece, IReadOnlyList<Piece> pieces, UVRemapService? uvRemap,
                                         IPluginLog log, Action<string> progress, RunLog runLog,
                                         Dictionary<string, AutoRefitDecisions.Pick?> readings,
                                         Dictionary<string, SourceReading> madeOnReadings, BodyFiles bodyFiles,
                                         CancellationToken ct)
    {
        var notes = runLog.Notes;
        string root = request.ModRoot;
        string race = piece.Race;
        bool male = BodySizeCatalog.IsMaleRace(race);
        string groupName = piece.Group ?? piece.GroupName;

        if (!request.Keys.Any(k => ForRace(k, "_top", race, request.Bodies)))
        {
            runLog.Add(piece, SizeStatus.Skipped, Codes.NoBodyForRace, "none of the bodies asked for is of its race");
            return 0;
        }
        if (piece.Unpaired)
        {
            runLog.Note(string.Format(Strings.SizeSet.UnpairedFmt, piece.Label), piece, SizeStatus.Skipped, Codes.Unpaired,
                        piece.Group);
            return 0;
        }
        if (request.Bodies.Count == 0)
        {
            runLog.Note(Strings.SizeSet.NoBodies, piece, SizeStatus.Skipped, Codes.NoBodies);
            return 0;
        }
        // The author's own sizes or styles of it: which one a body's size would come from is unknown.
        if (piece.Options.Select(o => RefitCore.Normal(o.File)).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            log.Information("[Proteus] size set: {0}: several models of it, not sized", piece.Label);
            runLog.Add(piece, SizeStatus.Skipped, Codes.AccessoryLeftOut, "several models of it (sizes or styles): not sized",
                       groupName);
            return 0;
        }

        progress(string.Format(Strings.SizeSet.ReadingFmt, piece.Label));
        void Note(string note) => log.Information("[Proteus] size set: {0}: {1}", piece.Label, note);
        void Unreadable() => runLog.Note(string.Format(Strings.SizeSet.UnreadableFmt, piece.Label), piece, SizeStatus.Skipped,
                                         Codes.Unreadable, groupName);
        var (sourceOption, file) = piece.Options[0];
        byte[]? bytes = null;
        ModelParts? garment = null;
        try
        {
            string path = BodySizeCatalog.ResolveCaseInsensitive(root, file);
            if (File.Exists(path))
            {
                bytes = File.ReadAllBytes(path);
                garment = ModelPartReader.Read(bytes);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Note($"{file} could not be read: {e.Message}");
        }
        if (bytes == null || garment == null)
        {
            Note($"{file} could not be read as a model");
            Unreadable();
            return 0;
        }

        using var nearness = BodySizeMatch.BeginReading();
        var redirects = PenumbraModMeta.ReadAllRedirects(root);
        var record = BodyRetargetWriter.ReadRecord(root);
        string first = request.Bodies[0].Dir;
        BodySizeCatalog? CatalogOf(string dir)
            => request.Bodies.FirstOrDefault(b => string.Equals(b.Dir, dir, StringComparison.OrdinalIgnoreCase))?.Catalog;

        // Rigged for YAS, or asked for: read once, when first needed (placing on "Made on", or sizing).
        bool? yasKnown = null;
        bool Yas() => yasKnown ??= request.Yas
                                   || SupportedBodies.IsYas(new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames,
                                                                                StringComparer.Ordinal));

        // ── what each part was made on: the piece in its own option, else the outfit's only one; read automatically ──
        // With no chest piece of its race in the mod at all, a jacket on the wrists slot is placed on "Made on"'s chest
        // as a glove-slot jacket is: its cover there first (CoversChest), then its option name, else --made-on-size.
        var sources = new Dictionary<string, AutoRefitDecisions.Pick?>(StringComparer.Ordinal);
        (BodyModIndex.Entry Body, EndMadeOnRead Read)? madeOn = null;
        (BodyModIndex.Entry Body, MadeOnFit Fit)? madeOnUnplaced = null;
        AutoRefitDecisions.Pick? SourceOf(string part)
        {
            if (sources.TryGetValue(part, out var known)) return known;
            AutoRefitDecisions.Pick? Read(SiblingPiece.Candidate c)
                => SiblingReading(request, c, part, (slot, r) => Preferred(request, slot, r, first), readings, Note,
                                  madeOnReadings);
            var siblings = SiblingPiece.Find(redirects, record, file, part, race, Note);
            var found = AccessorySource(siblings, () => OutfitPiece(pieces, piece, part), Read, SlotName(part), Note);
            if (found == null && WristsMadeOnBody(request, piece, pieces, part, siblings.Count) is { } madeOnBody)
                found = PlaceOnMadeOn(madeOnBody);
            return sources[part] = found;
        }
        AutoRefitDecisions.Pick? PlaceOnMadeOn(BodyModIndex.Entry body)
        {
            if (JacketCoverChest(body, race, Yas(), request.MadeOnSize) is not { } on) return null;
            var (chest, _) = bodyFiles.Of(body.Catalog.PathOf(on));
            if (chest == null)
            {
                Note($"{body.Name} {on.Label} could not be read: its cover not measured");
                return null;
            }
            float share = AccessoryCover.Share(garment, chest);
            bool jacket = CoversChest(share);
            Note($"covers {share:P1} of {body.Name} {on.Label}'s chest"
               + (jacket ? ": tried on Made on as a jacket" : ": not a jacket, not placed on Made on"));
            if (!jacket) return null;
            var read = PlaceJacketOnMadeOn(sourceOption, piece.Options.Select(o => o.Option).ToList(), request.MadeOnSize,
                                           body, race, Yas());
            if (read.How == EndMadeOnHow.None)
            {
                madeOnUnplaced = (body, read.Fit);
                Note(read.Why);
                return null;
            }
            madeOn = (body, read);
            return new AutoRefitDecisions.Pick(body.Dir, read.On!, read.Confidence, false);
        }

        // ── how much of each part it covers off the forearm: on its source body, else on the stand-in ──
        float CoverOf(string part)
        {
            string path, on;
            if (SourceOf(part) is { } pick && CatalogOf(pick.Dir) is { } cat)
                (path, on) = (cat.PathOf(pick.Option), $"{pick.Dir} / {pick.Option.Label}");
            else if (AccessoryStandIn(request, part, race) is { } standIn)
                (path, on) = (standIn.Path, $"{standIn.BodyName} / {standIn.SizeLabel} (no source: a stand-in)");
            else
            {
                Note($"no {SlotName(part)} body to measure it on: covers none of it");
                return 0f;
            }
            var (body, skin) = bodyFiles.Of(path);
            if (body == null)
            {
                Note($"{on} could not be read: covers none of its {SlotName(part)}");
                return 0f;
            }
            float share = AccessoryCover.ShareAboveForearm(garment, body, skin, chest: part == "_top",
                                                           why => Note($"{SlotName(part)} on {on}: {why}"));
            Note($"covers {share:P1} of {on} off the forearm");
            return share;
        }

        float chestCover = CoverOf("_top");
        // A jacket placed on "Made on" is a chest piece: what its hem covers of the legs rides onto each size's hips
        // (JacketHipsPair), as a glove-slot jacket's does — never a reason to leave it out as covering both.
        // Only once its chest reading makes it a garment there: a chest reading that fails closed (no forearm found,
        // weights that don't match) leaves the legs measured as before.
        var cover = WristsCover(chestCover, () => CoverOf("_dwn"),
                                jacket: madeOn != null && chestCover >= AccessoryCover.SizeSetGarment);
        var (outcome, covered) = AccessoryVerdict(cover, SourceOf,
            pick => CatalogOf(pick.Dir) is { } cat && AccessoryCover.ClearsSource(garment, cat.PathOf(pick.Option)));
        switch (outcome)
        {
            case AccessoryOutcome.NotAGarment:
                log.Information("[Proteus] size set: {0}: not a garment (covers {1:P1} of the chest, {2:P1} of the legs off "
                              + "the forearm; {3:P1} needed)", piece.Label, cover.Chest, cover.Legs, AccessoryCover.SizeSetGarment);
                runLog.Add(piece, SizeStatus.Skipped, Codes.NotAGarment,
                           $"covers {cover.Chest:P1} of the chest and {cover.Legs:P1} of the legs off the forearm: not a garment",
                           groupName);
                return 0;
            case AccessoryOutcome.BothParts:
                log.Information("[Proteus] size set: {0}: covers both chest and legs, not sized", piece.Label);
                runLog.Add(piece, SizeStatus.Skipped, Codes.AccessoryLeftOut, "covers both chest and legs: not sized",
                           groupName);
                return 0;
            case AccessoryOutcome.NoSource:
            case AccessoryOutcome.OffBody:
                Note(outcome == AccessoryOutcome.NoSource
                         ? $"covers its {SlotName(covered!)} but nothing readable says what it was made on"
                         : $"its cloth sits inside the {SlotName(covered!)} body it would be cut from");
                // "Made on" is tried for the chest only: a legs piece is said as before.
                var tried = covered == "_top" ? madeOn?.Body ?? madeOnUnplaced?.Body : null;
                var said = WristsUnsizedNote(piece.Label, outcome, tried?.Dir, tried?.Name,
                                             covered == "_top" ? madeOnUnplaced?.Fit : null, covered == "_top" && madeOn != null);
                runLog.Note(said.Note, piece, SizeStatus.Skipped, said.Code, groupName);
                return 0;
        }
        // "Made on" placed the chest only: a piece sized as the legs is said and sized as before.
        var placedJacket = ChestOnly(covered, madeOn);
        if (placedJacket is { } placedOn)
        {
            Note(placedOn.Read.Why);
            Note("placed on Made on as a jacket: its hem on the legs rides onto each size's hips");
        }

        string part = covered!;
        var pick = SourceOf(part)!;
        var sourceEntry = request.Bodies.First(b => string.Equals(b.Dir, pick.Dir, StringComparison.OrdinalIgnoreCase));
        var sourceCat = sourceEntry.Catalog;
        string sourcePath = sourceCat.PathOf(pick.Option);
        log.Information("[Proteus] size set: {0} sized as the {1}, made on {2} / {3} ({4})", piece.Label, SlotName(part),
                        sourceEntry.Name, pick.Option.Label, pick.Confidence);

        // ── where the sizes go: the same bookkeeping as a chest or legs piece's ──
        bool yas = Yas();
        using var group = new SizeGroup(request, runLog, piece);
        foreach (string key in request.Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (!ForRace(key, part, race, request.Bodies)) continue;
            var (body, target, missing) = BodyFor(key, part, yas, request.Bodies, sourceEntry, notes, piece.Label);
            if (missing != null)
                runLog.Add(piece, SizeStatus.Skipped, Codes.NotInstalled, missing, group.Name, body: key, yas: yas);
            if (body == null || target == null) continue;
            var targetCat = target.Catalog;
            bool across = !string.Equals(target.Dir, pick.Dir, StringComparison.OrdinalIgnoreCase);
            var targetMask = RefitCore.MaskOf(target.Dir, targetCat, part, null, RefitCore.RaceNumber(race));

            foreach (var size in SupportedBodies.SizesFor(body, across ? null : pick.Option.Rel))
            {
                ct.ThrowIfCancellationRequested();
                string option = SupportedBodies.OptionName(body, size);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                void Out(SizeStatus status, string? code, string? reason, string? from = null, Measures? measures = null,
                         string? cutFrom = null)
                    => runLog.Add(piece, status, code, reason, group.Name, option, key, target!.Dir, body!.Yas, from: from,
                                  cutFrom: cutFrom, measures: measures,
                                  seconds: status == SizeStatus.Made ? clock.Elapsed.TotalSeconds : null);
                if (group.AlreadyThere(option, request.Remake))
                {
                    log.Information("[Proteus] size set: {0}: \"{1}\" already there", piece.Label, option);
                    AlreadyOut(group, option, (code, why) => Out(SizeStatus.Skipped, code, why));
                    continue;
                }
                if (TargetRel(false, across, size, pick.Option.Rel) is not { } rel
                    || OptionByFile(targetCat.For(part, race), rel) is not { } to)
                {
                    string said = string.Format(Strings.SizeSet.NoSuchSizeFmt, piece.Label, option, target.Name);
                    notes.Add(said);
                    Out(SizeStatus.Skipped, Codes.NoSuchSize, said);
                    continue;
                }
                if (AutoRefitDecisions.SameFile(pick.Dir, pick.Option, target.Dir, to))
                {
                    log.Information("[Proteus] size set: {0}: {1} is the size it was made on", piece.Label, option);
                    Out(SizeStatus.Skipped, Codes.MadeOnIt, "the size it was made on");
                    continue;
                }

                progress(string.Format(Strings.SizeSet.WorkingFmt, piece.Label, option));
                if (BodyRetarget.BuildPair(part, sourcePath, targetCat.PathOf(to), SlotName(part), male,
                                           RefitCore.MaskOf(pick.Dir, sourceCat, part, null), targetMask?.Onto(to), uvRemap,
                                           out var pair) is { } refusal)
                {
                    notes.Add(string.Format(Strings.SizeSet.RefusedFmt, piece.Label, option, refusal));
                    Out(SizeStatus.Refused, Codes.RefusedPair, refusal);
                    continue;
                }
                // A jacket placed on "Made on": its hem follows onto the new size's hips, as a glove-slot jacket's does.
                var pairs = new List<BodyRetarget.SlotPair> { pair };
                if (placedJacket is { } jacket)
                {
                    var (legsPair, why) = JacketHipsPair(jacket.Read.Own, size, across, pick.Dir, sourceCat, target.Dir,
                                                         targetCat, race, male, RefitCore.MaskOf(pick.Dir, sourceCat, "_dwn", null),
                                                         legsTo => RefitCore.MaskOf(target.Dir, targetCat, "_dwn", null,
                                                                                    RefitCore.RaceNumber(race))?.Onto(legsTo),
                                                         uvRemap);
                    if (legsPair is { } legs)
                    {
                        pairs.Add(legs);
                        log.Information("[Proteus] size set: {0} {1}: hips: {2}", piece.Label, option,
                                        legs.Correspondence.Describe());
                    }
                    else
                        log.Information("[Proteus] size set: {0} {1}: hips left as they are: {2}", piece.Label, option, why ?? "");
                }
                var plan = RefitCore.PlanAccessoryRefit(garment, bytes, pairs, part == "_top" ? "_top" : null, across,
                                                        out var pieceNames,
                                                        line => log.Debug("[Proteus] size set: {0}", line),
                                                        line => log.Warning("[Proteus] size set: {0}", line));
                int folded = CrossSexRefit.ClothFolded(bytes, plan,
                    debug: line => log.Debug("[Proteus] size set: {0} {1}: {2}", piece.Label, option, line),
                    warn: line => log.Warning("[Proteus] size set: {0} {1}: {2}", piece.Label, option, line));
                log.Information("[Proteus] size set: {0} onto {1} as the {2} (moved up to {3:F1} mm, {4} folded)",
                                piece.Label, option, SlotName(part), plan.Report.WorstMove * 1000f, folded);
                if (RefitCore.ReleasedLog(plan.Report, pieceNames) is { } released)
                    log.Information("[Proteus] size set: {0} {1}: let go of kept piece(s) that would sink moved whole: {2}",
                                    piece.Label, option, released);
                string fromLabel = RefitCore.LabelFrom(across ? sourceEntry.Name : null, [pick.Option.Label]);
                // Stopped while this size was made: it is not saved — Stop keeps what was saved before it.
                ct.ThrowIfCancellationRequested();
                if (group.Save(target.Dir, fromLabel,
                               [new BodyRetargetWriter.Refit(option, plan.Model, to.Label, null, plan.Materials)],
                               sourceOption, notes, garmentRel: SourceFileOf(piece, redirects, group.Name, sourceOption)))
                {
                    Out(SizeStatus.Made, null, null, fromLabel, Measures.Of(plan, folded), sourceOption);
                    if (placedJacket is { } placed)
                        foreach (string warning in EndMadeOnWarnings(piece.Label, sourceOption, placed.Read, placed.Body.Name))
                            AddWarningOnce(runLog, warning);
                }
                else
                    Out(SizeStatus.Failed, Codes.SaveFailed, notes[^1]);
            }
        }
        group.RestoreDefault();
        return group.Saved;
    }

    /// <summary>
    /// A "Made on" placement, kept only for a piece sized as the chest: placed and then sized as the legs (its chest
    /// reading failed closed), nothing "Made on" is said or done for it — no placement line, hips or warning.
    /// </summary>
    internal static T? ChestOnly<T>(string? covered, T? placed) where T : struct => covered == "_top" ? placed : null;

    /// <summary>
    /// What a wrists piece covers of the chest and legs off the forearm. A jacket placed on "Made on" whose chest reading
    /// makes it a garment there is a chest piece: its legs are never read — what its hem covers rides onto each size's
    /// hips (<see cref="JacketHipsPair"/>), as a glove-slot jacket's does — so it is never left out as covering both,
    /// whichever body the legs stand-in would be.
    /// </summary>
    internal static AccessoryCover.Cover WristsCover(float chest, Func<float> legs, bool jacket)
        => new(chest, jacket ? 0f : legs());

    /// <summary>
    /// What is said of a wrists piece left unsized for want of a body to cut it from: as a piece placed on "Made on"
    /// when that was tried on it — why it could not be placed there (<see cref="UnreadableNote"/>), or, placed, that its
    /// cloth sits inside the size it was placed on; else "couldn't tell", as before.
    /// </summary>
    /// <param name="madeOnDir">The "Made on" body tried, or null when none was.</param>
    /// <param name="unplacedFit">Why placing it there failed; null when it was placed or never tried.</param>
    /// <param name="placed">It was placed on "Made on".</param>
    internal static (string Note, string Code) WristsUnsizedNote(string label, AccessoryOutcome outcome, string? madeOnDir,
                                                                 string? madeOnName, MadeOnFit? unplacedFit, bool placed)
    {
        if (madeOnDir != null && outcome == AccessoryOutcome.NoSource && unplacedFit is { } fit)
            return UnreadableNote(label, madeOnDir, madeOnName, false, [fit], noneParsed: false);
        if (madeOnDir != null && outcome == AccessoryOutcome.OffBody && placed)
            return (string.Format(Strings.SizeSet.NotMadeOnFmt, label, madeOnName ?? madeOnDir), Codes.NotMadeOn);
        return (string.Format(Strings.SizeSet.UnreadableFmt, label), Codes.Unreadable);
    }
}
