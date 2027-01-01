using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// What became of every size a run considered, for a caller that sorts mods by it (the headless size set's report, see
/// <see cref="SizeSetBatch"/>). Kept beside the notes, never instead of them: the panel shows the notes as before.
/// </summary>
internal static partial class SizeSetRefit
{
    internal enum SizeStatus { Made, Refused, Skipped, Failed }

    /// <summary>How a made size came out, measured on the plan that was saved.</summary>
    /// <param name="Folded">Cloth faces the refit turned over — the garment's own cloth only, a body mod's extras and non-finite
    /// corners left out (<see cref="CrossSexRefit.ClothFolded(byte[], BodyRetarget.Planned, System.Action{string}?, System.Action{string}?, System.Action{string}?)"/>) — the number its log line says (#102),
    /// the same count for every kind of size; 0 for a shoe or glove whose shape is the author's.</param>
    /// <param name="SkinOnly">A shoe or glove whose shape is the author's, only its skin redrawn: no plan, so its moves
    /// are 0 and the rest unknown.</param>
    internal sealed record Measures(int Folded, int? Unmatched, float? WorstMoveMm, float? WorstPushMm, int? Pushed,
                                    float? SnapRate, int? ShapeFallbacks, double? Coverage = null, bool SkinOnly = false)
    {
        internal static Measures Of(BodyRetarget.Planned plan, int folded, double? coverage = null)
            => new(folded, plan.Report.Missed, plan.Report.WorstMove * 1000f, plan.Report.WorstPush * 1000f,
                   plan.Report.Pushed, plan.Report.SnapRate, plan.Report.ShapeFallbacks, coverage);

        internal static readonly Measures SkinOnlyEnd = new(0, null, 0f, 0f, null, null, null, SkinOnly: true);
    }

    /// <summary>One size of one piece, and what became of it.</summary>
    /// <param name="Body">The size table's key ("rue", "tbse").</param>
    /// <param name="BodyMod">The body mod's folder it was refitted onto.</param>
    /// <param name="ReasonCode">Why it was not made, for a script; <see cref="Reason"/> says it for a person.</param>
    /// <param name="From">The body and size it was cut from ("Neolithe M").</param>
    /// <param name="CutFrom">The author's option it was cut from: which of the mod's own models the refit read.</param>
    internal sealed record SizeOutcome(string Piece, string GamePath, string Slot, string? Group, string? Option,
                                       string? Body, string? BodyMod, bool Yas, bool Men, SizeStatus Status,
                                       string? ReasonCode, string? Reason, string? From = null, Measures? Measures = null,
                                       double? Seconds = null, string? CutFrom = null);

    /// <summary>
    /// Everything a run says: its notes and warnings, as the panel shows them, and every size's outcome. Made by the
    /// caller and filled as the run goes, so a run stopped partway still tells what it saved.
    /// </summary>
    internal sealed class RunLog
    {
        internal List<string> Notes { get; } = [];
        internal List<string> Warnings { get; } = [];
        internal List<SizeOutcome> Sizes { get; } = [];

        /// <summary>Sizes made: a legs or shoe size saved into its chest's option counts on its own.</summary>
        internal int Made => Sizes.Count(s => s.Status == SizeStatus.Made);

        /// <summary>Whether the run wrote any file into the mod, a save that failed afterwards included: Penumbra must be
        /// told then, and only then (#173).</summary>
        internal bool Touched { get; private set; }
        internal void Touch() => Touched = true;

        internal void Add(Piece piece, SizeStatus status, string? code, string? reason, string? group = null,
                          string? option = null, string? body = null, string? bodyMod = null, bool yas = false,
                          bool men = false, string? from = null, Measures? measures = null, double? seconds = null,
                          string? gamePath = null, string? cutFrom = null)
            => Sizes.Add(new SizeOutcome(piece.Label, gamePath ?? piece.GamePath, piece.Slot, group, option, body, bodyMod,
                                         yas, men, status, code, reason, from, measures, seconds, cutFrom));

        /// <summary>A note the author reads, kept as the size's reason too.</summary>
        internal void Note(string note, Piece piece, SizeStatus status, string code, string? group = null,
                           string? option = null, string? body = null, string? bodyMod = null, bool yas = false,
                           bool men = false, string? gamePath = null)
        {
            Notes.Add(note);
            Add(piece, status, code, note, group, option, body, bodyMod, yas, men, gamePath: gamePath);
        }
    }

    /// <summary>A mod with no chest, legs, shoe or glove of its own: said once, for the whole mod.</summary>
    internal static void NoPieces(RunLog runLog)
    {
        runLog.Notes.Add(Localization.Strings.SizeSet.NoPieces);
        runLog.Sizes.Add(new SizeOutcome("", "", "", null, null, null, null, false, false, SizeStatus.Skipped,
                                         Codes.NoPieces, Localization.Strings.SizeSet.NoPieces));
    }

    /// <summary>The <see cref="SizeOutcome.ReasonCode"/>s.</summary>
    internal static class Codes
    {
        internal const string RefusedPair = "refused-pair";
        internal const string RefusedMen = "refused-men";
        internal const string NotInstalled = "not-installed";
        internal const string NoSuchSize = "no-such-size";
        internal const string AlreadyThere = "already-there";
        internal const string AuthorsOwn = "authors-own";
        internal const string MadeOnIt = "made-on-it";
        /// <summary>As <see cref="MadeOnIt"/>, but an earlier run made that size from another "Made on": it is left.</summary>
        internal const string MadeOnItStale = "made-on-it-stale";
        internal const string NoChestOption = "no-chest-option";
        internal const string NoOwnLegs = "no-own-legs";
        internal const string NoSource = "no-source";
        internal const string NoSourceMen = "no-source-men";
        internal const string Unreadable = "unreadable";
        internal const string NotMadeOn = "not-made-on";
        internal const string EndsUnreadable = "ends-unreadable";
        internal const string Unpaired = "unpaired";
        internal const string EndNoLead = "end-no-lead";
        internal const string NoPieces = "no-pieces";
        internal const string NoBodies = "no-bodies";
        internal const string NoBodyForRace = "no-body-for-race";
        internal const string MenGroupTaken = "men-group-taken";
        /// <summary>An author's group has the name the sizes' own group would get (<c>SizeSetRefit.SharedEnds.cs</c>).</summary>
        internal const string GroupTaken = "group-taken";
        /// <summary>A men's shoe or glove women borrow could not be made a women's model.</summary>
        internal const string NotBaked = "not-baked";
        internal const string MenMapsMissing = "men-maps-missing";
        internal const string NoGameData = "no-game-data";
        internal const string SameSkin = "same-skin";
        internal const string NoEnd = "no-end";
        internal const string SaveFailed = "save-failed";
        internal const string PieceFailed = "piece-failed";
        internal const string EndsLeftOut = "ends-left-out";
        internal const string AuthorsMens = "authors-mens";
        /// <summary>A wrists piece covering too little of the chest or legs off the forearm: jewellery, nothing to do.</summary>
        internal const string NotAGarment = "not-a-garment";
        /// <summary>A wrists garment not sized: it covers both chest and legs, or comes in several models.</summary>
        internal const string AccessoryLeftOut = "accessory-left-out";
    }

    /// <summary>
    /// The shoes and gloves "Include shoes and gloves" left out: one note naming them all, and one outcome each, so a run
    /// with the box off never drops them silently. Nothing for none.
    /// </summary>
    internal static void SayEndsLeftOut(RunLog runLog, IReadOnlyList<Piece> leftOut)
    {
        if (leftOut.Count == 0) return;
        string note = string.Format(Localization.Strings.SizeSet.EndsLeftOutFmt, string.Join(", ", leftOut.Select(p => p.Label)));
        runLog.Notes.Add(note);
        foreach (var piece in leftOut) runLog.Add(piece, SizeStatus.Skipped, Codes.EndsLeftOut, note);
    }
}
