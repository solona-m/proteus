using System;
using System.Collections.Generic;
using System.Linq;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;

namespace Proteus.Services;

/// <summary>
/// A jacket modelled on the gloves slot (Cyberfluff 2077 Bomber Jacket: e6116 gloves, its cloth over the whole torso),
/// sized on the body chosen under "Made on" when nothing else can place it: no route of its own reads it (its arm and
/// hand skin is alike on every body) and no chest piece in its option sizes it. Placed on that body's chest size its
/// option name gives, else the CLI's --made-on-size, and from there sized as any glove is (<c>SizeSetRefit.Ends.cs</c>):
/// the hand kept, the arm and torso refitted onto every chest size of every body.
/// <para/>
/// Never placed by its own skin, unlike a chest piece (KAN-6 reads skin first): every chest size of a body has the same
/// arms, so a ranking of arm skin can only tie and fall to the first size listed — a wrong bust, the given size passed
/// over, and no warning. Nor by its cloth, which a loose jacket clears on a smaller bust than it was made on. The rules,
/// with no file read here. The same placing serves a jacket moved onto the wrists slot (<see cref="WristsMadeOnBody"/>),
/// sized as a wrists piece (<c>SizeSetRefit.Accessories.cs</c>).
/// </summary>
internal static partial class SizeSetRefit
{
    /// <summary>
    /// How much of the "Made on" body's chest skin a glove's cloth covers, at least, to be a jacket: the accessory refit's
    /// share for a piece with no chest piece beside it (<see cref="AccessoryCover.Alone"/>) — only a garment over the
    /// torso, never a long glove.
    /// </summary>
    internal const float JacketCoverAtLeast = AccessoryCover.Alone;

    /// <summary>
    /// The "Made on" body a glove may be sized on as a jacket: a glove that follows no chest and is not left unpaired,
    /// with "Made on" set to an installed body that has chest sizes of the glove's race. Null otherwise — and the glove is
    /// said as before. Whether it is a jacket at all is its cover's to say (<see cref="CoversChest"/>).
    /// </summary>
    internal static BodyModIndex.Entry? JacketMadeOnBody(Request request, Piece piece)
    {
        if (piece.Slot != "_glv" || piece.FollowsChest || piece.Unpaired) return null;
        return MadeOnChestBody(request, piece.Race);
    }

    /// <summary>The installed body "Made on" names, when it has chest sizes of the race; else null.</summary>
    internal static BodyModIndex.Entry? MadeOnChestBody(Request request, string race)
    {
        if (request.MadeOn is not { } dir) return null;
        var body = request.Bodies.FirstOrDefault(b => string.Equals(b.Dir, dir, StringComparison.OrdinalIgnoreCase));
        return body != null && body.Catalog.For("_top", race).Count > 0 ? body : null;
    }

    /// <summary>
    /// The "Made on" body a garment modded onto the wrists slot may be placed on as a jacket (Cyberfluff 2077 Bomber
    /// Jacket moved onto the Acacia Bracelet): asked as a chest piece only, with no chest piece of its race anywhere in
    /// the mod — none beside it, none in the outfit — and "Made on" set to an installed body with chest sizes of its race.
    /// Null otherwise, and the piece is said as before. Whether it is a jacket is its cover's to say
    /// (<see cref="CoversChest"/>), measured on that body's chest.
    /// </summary>
    /// <param name="part">The part its source is asked for ("_top" or "_dwn"): never the legs.</param>
    /// <param name="chestSiblings">The chest pieces in its own option (<see cref="SiblingPiece.Find"/>).</param>
    internal static BodyModIndex.Entry? WristsMadeOnBody(Request request, Piece piece, IReadOnlyList<Piece> pieces, string part,
                                                         int chestSiblings)
    {
        if (piece.Slot != "_wrs" || piece.Unpaired || part != "_top" || chestSiblings > 0) return null;
        if (pieces.Any(p => p.Slot == "_top" && p.Race == piece.Race)) return null;
        return MadeOnChestBody(request, piece.Race);
    }

    /// <summary>
    /// The legs a jacket's hem rides onto beside its chest (<see cref="JacketHips"/>), as a body pair: null with the
    /// reason when either legs is unknown, not installed, the same file, or refused — the hips are then left as they are.
    /// Each side's legs mask is given for the legs; a chest's is never used for them.
    /// </summary>
    internal static (BodyRetarget.SlotPair? Pair, string? Why) JacketHipsPair(
        TrustedSize? own, SupportedBodies.Size? size, bool across, string sourceDir, BodySizeCatalog sourceCat,
        string targetDir, BodySizeCatalog targetCat, string race, bool male, BodyRetarget.BodyDraw? sourceLegsMask,
        Func<BodyOption, BodyRetarget.BodyDraw?> targetLegsMask, UVRemapService? uvRemap)
    {
        if (JacketHips(own, size, across) is not { } h) return (null, "no legs known for it");
        if (OptionByFile(sourceCat.For("_dwn", race), h.SourceLegsRel) is not { } legsFrom
            || OptionByFile(targetCat.For("_dwn", race), h.TargetLegsRel) is not { } legsTo)
            return (null, "the legs are not installed");
        if (AutoRefitDecisions.SameFile(sourceDir, legsFrom, targetDir, legsTo)) return (null, "the same legs");
        if (BodyRetarget.BuildPair("_dwn", sourceCat.PathOf(legsFrom), targetCat.PathOf(legsTo), SlotName("_dwn"), male,
                                   sourceLegsMask, targetLegsMask(legsTo), uvRemap, out var legsPair) is { } refused)
            return (null, refused);
        return (legsPair, null);
    }

    /// <summary>
    /// The "Made on" body's chest a glove's cover is measured on: the size --made-on-size gives, when the body has it;
    /// else its table's M; else its table's first size; else its first chest of the race.
    /// </summary>
    internal static BodyOption? JacketCoverChest(BodyModIndex.Entry madeOn, string race, bool yas, string? madeOnSize)
    {
        var chests = madeOn.Catalog.For("_top", race);
        if (SupportedBodies.MadeOnTable(madeOn, "_top", race, yas) is { } table)
        {
            var sizes = new[]
            {
                madeOnSize != null ? SupportedBodies.SizeNamed(madeOnSize, table) : null,
                table.Sizes.FirstOrDefault(s => s.Name == "M"),
            }.Concat(table.Sizes);
            foreach (var size in sizes)
                if (size != null && OptionByFile(chests, size.Rel) is { } on)
                    return on;
        }
        return chests.FirstOrDefault();
    }

    /// <summary>Whether a glove's cloth covers enough of the chest to be a jacket (<see cref="JacketCoverAtLeast"/>).</summary>
    internal static bool CoversChest(float share) => share >= JacketCoverAtLeast;

    /// <summary>
    /// One of a glove-slot jacket's sizes placed on the "Made on" body's chest sizes: by its option name, else the size
    /// --made-on-size gave (<see cref="TrustOnOrGiven"/>, asked as a chest piece — its guard keeps every true glove and
    /// shoe off a given size, and a jacket is not one), else nowhere, with the reason. Never by its skin or cloth (see the
    /// type's summary); nothing measured, so Check in game says only how it was placed.
    /// </summary>
    /// <param name="pieceOptions">Every option name of the piece: one that gives a size keeps --made-on-size off them all.</param>
    /// <param name="yas">The jacket is rigged for YAS, or the run asks for YAS sizes: the body's YAS table.</param>
    internal static EndMadeOnRead PlaceJacketOnMadeOn(string? option, IReadOnlyList<string?> pieceOptions, string? madeOnSize,
                                                      BodyModIndex.Entry madeOn, string race, bool yas)
    {
        var table = SupportedBodies.MadeOnTable(madeOn, "_top", race, yas);
        var (trusted, fit, why) = TrustOnOrGiven(option, pieceOptions, madeOnSize, table, madeOn.Catalog, "_top", race,
                                                 followsChest: false);
        if (trusted is not { } t)
            return new EndMadeOnRead(EndMadeOnHow.None, null, Confidence.NoBodyMesh, null, null, fit,
                                     $"not placed on {madeOn.Name}: {why}");
        string by = t.Given ? $"by --made-on-size {madeOnSize}" : "by its name";
        return new EndMadeOnRead(EndMadeOnHow.Name, t.On, Confidence.NoBodyMesh, ClothOn: null, t, MadeOnFit.Trusted,
                                 $"taken as {madeOn.Name} {t.On.Label} {by} ({why})");
    }

    /// <summary>
    /// The hips a glove-slot jacket's hem rides onto beside its chest: the legs its placed size is worn with, onto the
    /// legs the target size is — the table's across body mods, the source's own family's within one. Null when either
    /// is unknown (Neolithe XS keeps the Small hips): the hips are left as they are, and the size is still made.
    /// </summary>
    internal static (string SourceLegsRel, string TargetLegsRel)? JacketHips(TrustedSize? own, SupportedBodies.Size? size,
                                                                             bool across)
    {
        if (own?.Legs is not { } legs || size == null) return null;
        string? target = across ? size.LegsRel : SupportedBodies.FamilyLegs(legs.Rel, size.Name);
        return target == null ? null : (legs.Rel, target);
    }

    /// <summary>
    /// Whether a target is the very size one of a jacket's sizes was placed on: that size is the author's, never remade —
    /// asked before a source is chosen, so the size placed there is never passed over and cut from a neighbour instead.
    /// </summary>
    internal static bool PlacedOnTarget(IEnumerable<AutoRefitDecisions.Pick> placed, string targetDir, BodyOption to)
        => placed.Any(p => AutoRefitDecisions.SameFile(p.Dir, p.Option, targetDir, to));

    /// <summary>
    /// Which of a jacket's placed sizes a target is cut from: the nearest of those that may go onto it
    /// (<see cref="Choose{T}"/>: body, then skin, then the author's order), as a chest piece's are. Null when none may.
    /// </summary>
    internal static (int Index, string Step, float Gap)? NearestJacketSource(
        IReadOnlyList<(SourceDistance D, string? WhyNot)> candidates)
    {
        var eligible = candidates.Select((c, i) => (Item: i, c.D, c.WhyNot)).Where(c => c.WhyNot == null)
                                 .Select(c => (c.Item, c.D)).ToList();
        if (eligible.Count == 0) return null;
        var (index, step, gap) = Choose(eligible);
        return (index, step, gap);
    }
}
