using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Dalamud.Plugin.Services;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>
/// Women's sizes of a shoe or glove women borrow from the men's model. The game draws a c0101 model on Midlander women,
/// bent to their shape, wherever no c0201 one exists; such a piece has only a men's path, so the women's bodies could not
/// be refitted onto. Each is baked into a c0201 model in memory — the very bend the game gives it — and sized by the
/// ordinary shoe run (<see cref="RunEndsPiece"/>) as a women's piece, saved at the c0201 path with the EQDP entry that
/// makes the game load it. The author's men's model is never written, and men wear it as before.
/// <para/>
/// Ticked apart (<see cref="SizeSetKeyKind.ForWomen"/>, "rue@men").
/// </summary>
internal static partial class SizeSetRefit
{
    /// <summary>What a shared piece is sized from: see <see cref="Piece.Shared"/>.</summary>
    /// <param name="DrawnPath">The c0101 path the author gives it at.</param>
    /// <param name="Models">Each of the author's files (<see cref="RefitCore.Normal"/>) as a women's model, with the
    /// metadata a size cut from it is saved with.</param>
    internal sealed record SharedBake(string DrawnPath,
                                      IReadOnlyDictionary<string, (byte[] Model, IReadOnlyList<object> Manipulations)> Models);

    /// <param name="Pieces">The shoes and gloves women borrow, as the author gives them.</param>
    /// <param name="GameUnreadable">There were shoes or gloves to ask about, and the game's data could not be read.</param>
    internal sealed record SharedEndsRead(IReadOnlyList<Piece> Pieces, bool GameUnreadable);

    private static readonly RacialModelBake.Route SharedRoute = new(CrossSexRefit.Men, CrossSexRefit.Women, Down: false);

    /// <summary>
    /// The men's shoes and gloves of a mod that Midlander women are drawn in too. Not one the author gives a women's model
    /// (ours never counts). Else the author's own EQDP says (<see cref="AuthorsWomensEqdp"/>), and with none, the game:
    /// women borrow it where the game has no women's model. None while the game's data can't be read — the deformer, a
    /// file always there, is asked for first, since a null answer alone is no proof that a model is missing.
    /// </summary>
    internal static SharedEndsRead SharedEndsOf(IReadOnlyList<Piece> pieces, string modRoot, Func<string, byte[]?>? readGameFile)
    {
        var mens = pieces.Where(p => p.Race == "0101" && IsEnd(p.Slot)).ToList();
        if (mens.Count == 0) return new SharedEndsRead([], false);
        var record = BodyRetargetWriter.ReadRecord(modRoot);
        var ours = OurFiles(record);
        var redirects = PenumbraModMeta.ReadAllRedirects(modRoot);
        mens = mens.Where(p => !redirects.Any(r => string.Equals(r.GamePath, WomensPathOf(p), StringComparison.OrdinalIgnoreCase)
                                                   && !IsOurFile(ours, r.File))).ToList();
        if (mens.Count == 0) return new SharedEndsRead([], false);
        if (readGameFile?.Invoke(OtherRaceWearer.PbdPath) is not { Length: > 0 }) return new SharedEndsRead([], true);
        var manipulations = AuthorsManipulations(modRoot, record);
        return new SharedEndsRead(mens.Where(p => AuthorsWomensEqdp(manipulations, WomensPathOf(p)) is { } hasModel
                                                      ? !hasModel
                                                      : readGameFile(WomensPathOf(p)) == null).ToList(), false);
    }

    /// <summary>Where a shared piece's women's sizes are saved: its c0201 path.</summary>
    internal static string WomensPathOf(Piece p) => RacialModelBake.WithRace(p.GamePath, CrossSexRefit.Women);

    /// <summary>Every metadata entry of the author's: the default data's, each option's and each combining group's
    /// containers', but none of ours.</summary>
    private static List<object> AuthorsManipulations(string modRoot, BodyRetargetWriter.Record? record)
    {
        var all = new List<object>(PenumbraModMeta.TryReadDefaultData(modRoot)?.Manipulations ?? []);
        foreach (var (name, group) in PenumbraModMeta.TryReadGroups(modRoot) ?? [])
            foreach (var option in PenumbraModMeta.FileOptionsOf(group) ?? [])
                if (record?.Options.Any(e => string.Equals(record.GroupOf(e), name, StringComparison.OrdinalIgnoreCase)
                                             && string.Equals(e.Name, option.Name, StringComparison.OrdinalIgnoreCase)) != true)
                    all.AddRange(option.Manipulations ?? []);
        foreach (var group in PenumbraModMeta.TryReadRawGroups(modRoot) ?? [])
            if (group.ValueKind == JsonValueKind.Object && group.TryGetProperty("Containers", out var containers)
                && containers.ValueKind == JsonValueKind.Array)
                foreach (var c in containers.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("Manipulations", out var m)
                        && m.ValueKind == JsonValueKind.Array)
                        all.AddRange(m.EnumerateArray().Select(e => (object)e));
        return all;
    }

    /// <summary>
    /// What the author's EQDP entries say of Midlander women's model at <paramref name="womensPath"/>: true when any gives
    /// them one, false when every one takes it away, null when there is none. Each slot has two bits, and the upper is the
    /// one that says the model is there (as the game's own tables against its files show). Numbers and strings are both
    /// read, since tools write either; <c>ShiftedEntry</c>, which Penumbra drops, is never needed.
    /// </summary>
    internal static bool? AuthorsWomensEqdp(IEnumerable<object> manipulations, string womensPath)
    {
        if (BodySizeCatalog.SlotOf(womensPath) is not { } slot || PenumbraManipulations.ParseSetId(womensPath, 'e') is not { } set)
            return null;
        var (name, modelBit) = slot == "_glv" ? ("Hands", 1 << 5) : ("Feet", 1 << 9);
        bool? has = null;
        foreach (object m in manipulations)
        {
            JsonElement e;
            try { e = m is JsonElement j ? j : JsonSerializer.SerializeToElement(m); }
            catch (Exception ex) when (ex is NotSupportedException or JsonException) { continue; }
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("Type", out var type)
                || !string.Equals(type.ToString(), "Eqdp", StringComparison.OrdinalIgnoreCase)
                || !e.TryGetProperty("Manipulation", out var body) || body.ValueKind != JsonValueKind.Object) continue;
            bool Is(string field, string want)
                => body.TryGetProperty(field, out var v) && string.Equals(v.ToString(), want, StringComparison.OrdinalIgnoreCase);
            int? Number(string field)
                => body.TryGetProperty(field, out var v)
                   && int.TryParse(v.ToString(), System.Globalization.NumberStyles.Integer,
                                   System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null;
            if (!Is("Race", "Midlander") || !Is("Gender", "Female") || !Is("Slot", name) || Number("SetId") != set
                || Number("Entry") is not { } entry) continue;
            has = has == true || (entry & modelBit) != 0;
        }
        return has;
    }

    /// <summary>
    /// A shared piece as the women's piece its sizes are made of, not yet baked. It follows and pairs with nothing: its
    /// sizes join the author's group only when that sizes this piece alone — else a size there would dress the outfit's
    /// other pieces unrefitted — and otherwise go into a group of ours: the one already holding this path, whatever the
    /// language or label it was named in, else one named after the piece. Apart from the author's is safe, as the author
    /// gives nothing at the c0201 path. An outfit's shoe and glove are named alike, after the option giving both, so there
    /// it is named after its slot and set instead.
    /// </summary>
    /// <param name="all">Every piece of the mod, those "Include shoes and gloves" leaves out too.</param>
    internal static Piece WomensPieceOf(Piece p, IReadOnlyList<Piece> all, string modRoot)
    {
        string path = WomensPathOf(p);
        bool alone = p.Group != null && !all.Any(o => !string.Equals(o.GamePath, p.GamePath, StringComparison.OrdinalIgnoreCase)
                                                      && string.Equals(o.Group, p.Group, StringComparison.OrdinalIgnoreCase));
        string? recorded = alone ? null : RefitCore.OwnGroupAt(BodyRetargetWriter.ReadRecord(modRoot), SharedRoute, p.GamePath,
                                                               RefitCore.SingleGroups(modRoot));
        bool sameName = all.Any(o => !string.Equals(o.GamePath, p.GamePath, StringComparison.OrdinalIgnoreCase)
                                     && string.Equals(o.GroupName, p.GroupName, StringComparison.OrdinalIgnoreCase));
        return OnItsOwn(p) with
        {
            GamePath = path, Race = "0201", Group = alone ? p.Group : null,
            GroupName = recorded ?? (sameName ? string.Format(Strings.Parts.RetargetGroupFmt, p.Label) : p.GroupName),
        };
    }

    /// <summary>A shared piece as it is sized for women, following none of the outfit: what it is offered by too.</summary>
    private static Piece OnItsOwn(Piece p) => p with { FollowsChest = false, FollowsLegs = false, Unpaired = false };

    /// <summary>The bytes of one of a piece's files: the women's model made of it for a shared piece, else the file as it
    /// is. Null when it is missing, or could not be made.</summary>
    private static byte[]? PieceBytes(string root, Piece piece, string file)
    {
        if (piece.Shared is { } shared) return shared.Models.TryGetValue(RefitCore.Normal(file), out var m) ? m.Model : null;
        string path = BodySizeCatalog.ResolveCaseInsensitive(root, file);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>The women's sizes of every shared shoe and glove, for the bodies ticked "for women". Nothing without one.</summary>
    /// <param name="all">Every piece of the mod (<see cref="ReadPieces"/>).</param>
    /// <param name="madeOnReadings">The run's readings on the "Made on" body: a boot beside women's legs follows the body
    /// those legs' sizes are cut from.</param>
    private static int RunSharedEnds(Request request, IReadOnlyList<Piece> all, UVRemapService? uvRemap, IPluginLog log,
                                     Action<string> progress, RunLog runLog,
                                     Dictionary<string, AutoRefitDecisions.Pick?> readings,
                                     Dictionary<string, SourceReading> madeOnReadings, CancellationToken ct)
    {
        var keys = SizeSetKey.Bodies(request.Keys, SizeSetKeyKind.ForWomen);
        if (keys.Count == 0 || !request.Ends) return 0;
        var shared = SharedEndsOf(all, request.ModRoot, request.ReadGameFile);
        if (shared.GameUnreadable)
        {
            runLog.Notes.Add(Strings.SizeSet.ForWomenNoGameData);
            return 0;
        }
        if (shared.Pieces.Count == 0) return 0;
        if (request.Across is not { } inputs)
        {
            log.Information("[Proteus] size set: no women's versions: the collection's skeletons were not asked for");
            return 0;
        }

        // The ordinary run from here: plain women's bodies, as for any women's shoe.
        var womens = request with { Keys = keys };
        int made = 0;
        foreach (var drawn in shared.Pieces)
        {
            ct.ThrowIfCancellationRequested();
            // Asked now, not before the loop: a piece just made may have added the group.
            var piece = WomensPieceOf(drawn, all, request.ModRoot);
            string group = piece.Group ?? piece.GroupName;
            try
            {
                if (piece.Group == null && BodyRetargetWriter.IsAuthorGroup(request.ModRoot, group))
                {
                    runLog.Note(string.Format(Strings.SizeSet.GroupTakenFmt, piece.Label, group), piece, SizeStatus.Skipped,
                                Codes.GroupTaken, group);
                    continue;
                }
                var (bake, warnings) = BakeShared(request, inputs, drawn, piece, group, log, runLog, ct);
                if (bake == null) continue;
                int saved = RunEndsPiece(womens, piece with { Shared = bake }, uvRemap, log, progress, runLog, readings, madeOnReadings,
                                         new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), ct);
                made += saved;
                if (saved > 0)
                    foreach (string warning in warnings) AddWarningOnce(runLog, warning);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                log.Error(e, "[Proteus] size set: {0} for women failed", piece.GamePath);
                runLog.Note(string.Format(Strings.SizeSet.PieceFailedFmt, piece.Label, e.Message), piece, SizeStatus.Failed,
                            Codes.PieceFailed, group);
            }
        }
        return made;
    }

    /// <summary>
    /// Each of the author's files of a shared piece made a women's model, once. One that can't be is noted with why and
    /// left out; null when none can.
    /// </summary>
    /// <param name="drawn">The piece as the author gives it, whose group its options are of.</param>
    private static (SharedBake? Bake, List<string> Warnings) BakeShared(Request request, AcrossInputs inputs, Piece drawn,
                                                                        Piece piece, string group, IPluginLog log,
                                                                        RunLog runLog, CancellationToken ct)
    {
        string root = request.ModRoot;
        var redirects = PenumbraModMeta.ReadAllRedirects(root);
        var groups = PenumbraModMeta.TryReadGroups(root);
        var defaults = PenumbraModMeta.TryReadDefaultData(root)?.Manipulations;
        // The skeletons and the deformer, asked for per file, read once.
        var game = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        byte[]? ReadGame(string path)
            => game.TryGetValue(path, out var known) ? known : game[path] = request.ReadGameFile?.Invoke(path);

        var models = new Dictionary<string, (byte[], IReadOnlyList<object>)>(StringComparer.Ordinal);
        var warnings = new List<string>();
        string women = ModelRace.Describe($"{CrossSexRefit.Women:D4}");
        foreach (var (option, file) in drawn.Options)
        {
            ct.ThrowIfCancellationRequested();
            string? why;
            byte[]? model = null;
            OtherRaceWearer.Made? made = null;
            OtherRaceWearer.Inputs? wearer = null;
            try
            {
                string? cutFrom = drawn.Group != null && option != null ? $"{drawn.Group} / {option}" : null;
                wearer = OtherRaceWearer.Gather(CrossSexRefit.Women, drawn.GamePath, ReadGame, inputs.ResolveCollection,
                    path => OtherRaceRefit.CarriedFile(redirects, cutFrom, path) is { } rel ? ReadModFile(root, rel) : null,
                    OtherRaceRefit.EstEntriesFor(groups, defaults, cutFrom),
                    (path, e) => log.Warning(e, "[Proteus] size set: {0} could not be read", path));
                (model, made, why) = BakeForWomen(ReadModFile(root, file), wearer);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.Warning(e, "[Proteus] size set: {0} could not be made a women's model", file);
                why = e.Message;
            }
            if (model == null || made == null)
            {
                runLog.Note(string.Format(Strings.SizeSet.PieceFailedFmt, option == null ? piece.Label : $"{piece.Label} / {option}", why),
                            piece, SizeStatus.Refused, Codes.NotBaked, group, option);
                continue;
            }
            log.Information("[Proteus] size set: {0}: {1} baked from c{2:D4} to c{3:D4}", piece.Label, option ?? file,
                            SharedRoute.Drawn, SharedRoute.To);
            models[RefitCore.Normal(file)] = (model, VersionManipulations(SharedRoute, made.Est, piece.GamePath));

            void Warn(string what) => warnings.Add(string.Format(Strings.SizeSet.WarningFmt, piece.Label, option ?? group, what));
            if (made.Moves is { Count: > 0 } moves)
                Warn(string.Format(Strings.Parts.RetargetRaceBonesMovedFmt, women, moves.Count, SkeletonRemap.Describe(moves)));
            if (made.NeedsSkeleton is { Count: > 0 } needs)
                Warn(string.Format(Strings.Parts.RetargetRaceNeedsSkeletonFmt, women,
                                   Gui.BodyRetargetPanel.SkeletonMod(wearer?.ModdedFrom), needs.Count, string.Join(", ", needs.Take(12))));
        }
        return (models.Count == 0 ? null : new SharedBake(drawn.GamePath, models), warnings);
    }

    /// <summary>One men's model as the game draws it on a Midlander woman, or null and why.</summary>
    internal static (byte[]? Model, OtherRaceWearer.Made? Made, string Why) BakeForWomen(byte[]? bytes, OtherRaceWearer.Inputs wearer)
    {
        if (bytes == null || ModelSkinReader.Read(bytes, null, null) is not { } skin) return (null, null, Strings.Parts.Unreadable);
        var made = OtherRaceWearer.Build(wearer, skin);
        if (made.Wearer is not { } who) return (null, made, made.Refusal);
        if (made.Renames is { Count: > 0 } renames)
        {
            if (SkeletonRemap.Rename(bytes, renames, out string refusal) is not { } renamed)
                return (null, made, SkeletonRemap.RenameRefusal(refusal));
            bytes = renamed;
        }
        var model = SharedRoute.Into(bytes, who, out string why);
        return (model, made, why);
    }

    /// <summary>
    /// A shared piece's size with its leftover skin drawn with the new body's material, ready to save: null, with why, when
    /// a skin material is left that no body it went onto ships, which would crash the game.
    /// </summary>
    /// <param name="bodies">Every body file it went onto, the leg or arm first.</param>
    private static (BodyRetarget.Planned? Plan, string Refusal) FinishShared(BodyRetarget.Planned plan, IReadOnlyList<string> bodies,
                                                                             IPluginLog log)
    {
        var (saved, _, refusal) = RefitCore.Finish(plan, SharedRoute, who: null, bodies, log);
        return (saved, refusal);
    }
}
