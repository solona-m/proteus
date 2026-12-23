namespace Proteus.Services;

/// <summary>
/// What to do with the record of having equipped the invisible-glasses carrier
/// (<see cref="Configuration.InjectedGlasses"/>), given one reading of Glamourer's state and one of the models the
/// game is drawing.
/// <para/>
/// Pure, and separate from <see cref="CompositorService"/>, because the record is load-bearing in a way that is easy
/// to miss: the carrier is a real item a player can own, and the record is the only thing that lets Proteus take its
/// own pair back off. The one way a pair Proteus did not equip becomes ours is <see cref="EvaluateAdoption"/>: while the
/// invisible-glasses option is on, Glamourer reporting EXACTLY the carrier's row (a design or automation saved while
/// our pair was on puts it back with no record) — never another row on the same model set. Clear it while the pair is still on the player's face and the carrier
/// shows its real frames for good — Proteus will neither hide it (the shell moves to another host) nor remove it
/// ("no record of equipping it"). The player's only way out is to clear the slot in Glamourer by hand.
/// <para/>
/// The reading that gets this wrong is "no glasses worn" taken while our carrier's model is still drawn.
/// <see cref="CompositorService.ReconcileInvisibleGlasses"/> runs off the redraw hook, so the state read and the model
/// walk are from different instants, and mid-redraw they disagree. That is a race, not a removal.
/// </summary>
internal static class GlassesRecord
{
    internal enum Decision
    {
        /// <summary>The reading agrees with the record, or there is no record. Nothing to do.</summary>
        Keep,

        /// <summary>
        /// The reading cannot be trusted — Glamourer's state was unreadable, or it disagrees with the drawn models
        /// the way a redraw in flight makes it disagree. Hold the record and decide on a settled reading.
        /// </summary>
        Hold,

        /// <summary>Our pair is genuinely gone. Drop the record.</summary>
        Forget,

        /// <summary>
        /// Another item now draws our carrier's model — the player put their own pair on. Drop the record, and move
        /// the shell off it, or it renders on an item that is not ours to rewrite.
        /// </summary>
        ForgetAndRelease,
    }

    /// <param name="recorded">We recorded equipping the carrier (<see cref="Configuration.InjectedGlasses"/>).</param>
    /// <param name="wornRow">The Glasses sheet row Glamourer reports (0 = none), or null if its state was unreadable.</param>
    /// <param name="ourItemId">The carrier's own sheet row.</param>
    /// <param name="ourModelDrawn">The carrier's model set is among the head "_met" models the game is drawing.</param>
    internal static Decision Evaluate(bool recorded, ulong? wornRow, ulong ourItemId, bool ourModelDrawn)
    {
        // Nothing to lose: without a record there is no ownership to drop.
        if (!recorded) return Decision.Keep;

        // An unreadable state is not evidence of anything.
        if (wornRow is not { } worn) return Decision.Hold;

        // Still ours.
        if (worn == ourItemId) return Decision.Keep;

        if (worn == 0)
            // "Nothing worn" while the model is still on the character is the redraw race described above. Once the
            // redraw settles the model leaves the walk too, and the next reading forgets it properly.
            return ourModelDrawn ? Decision.Hold : Decision.Forget;

        // A different pair. It only needs releasing when it draws OUR carrier's model; otherwise ours simply went.
        return ourModelDrawn ? Decision.ForgetAndRelease : Decision.Forget;
    }

    /// <summary>A custom (model-only) Glasses item Glamourer reports: no sheet row, never our carrier, never "none".</summary>
    internal const ulong CustomGlassesRow = ulong.MaxValue;

    /// <summary>
    /// The Glasses sheet row in a Glamourer bonus item id (0 = none). Glamourer packs a sheet item as
    /// <c>row | BonusItemFlag(1&lt;&lt;49)</c>, and a custom one — its "Nothing" included — as
    /// <c>model | variant&lt;&lt;16 | slot&lt;&lt;24 | CustomFlag(1&lt;&lt;48) | BonusItemFlag</c>. Masking the flags alone read
    /// "Nothing" as 16777216 (the slot bits), so "no glasses" never came out as 0 and the redraw race's Hold never
    /// fired (in-game QA, build 1535).
    /// </summary>
    internal static ulong RowOfBonusId(ulong bonusId)
    {
        const ulong customFlag = 1UL << 48;
        if ((bonusId & customFlag) != 0)
            return (bonusId & 0xFFFF) == 0 ? 0 : CustomGlassesRow;   // model 0 is Glamourer's "Nothing"
        return bonusId & 0x0000_FFFF_FFFF_FFFFUL;
    }

    /// <summary>A worn row for the log: a custom item has no number to give.</summary>
    internal static string Describe(ulong row) => row == CustomGlassesRow ? "a custom glasses item" : $"item #{row}";

    // ── Taking over a carrier we have no record of ───────────────────────────────────────────────────

    internal enum Adoption
    {
        /// <summary>Not a candidate: the option is off, we already hold a record, our set is not drawn, or our own
        /// removal may still be in the walk.</summary>
        NotEligible,

        /// <summary>Glamourer reports exactly the carrier's row: take it over as ours.</summary>
        Adopt,

        /// <summary>Another row (or none) is worn on the carrier's model set — the player's own pair.</summary>
        NotOurs,

        /// <summary>Glamourer's state could not be read; decide on a later reading.</summary>
        Unreadable,
    }

    private static bool InRemovalGrace(long? msSinceOurRemoval)
        => msSinceOurRemoval is { } since && since >= 0 && since <= CarrierDecisions.RemovalGraceMs;

    /// <summary>The gate before any Glamourer read (no IPC).</summary>
    /// <param name="featureOn">The invisible-glasses option is on.</param>
    /// <param name="recorded">We already hold a record of equipping the carrier.</param>
    /// <param name="ourModelDrawn">The walk shows the carrier's model set.</param>
    /// <param name="msSinceOurRemoval">Since Proteus last took its pair off; null when it has not.</param>
    internal static bool MayAdopt(bool featureOn, bool recorded, bool ourModelDrawn, long? msSinceOurRemoval)
        => featureOn && !recorded && ourModelDrawn && !InRemovalGrace(msSinceOurRemoval);

    /// <summary>
    /// After the read: adopt only when Glamourer's worn row is exactly <paramref name="ourItemId"/>. Re-applies
    /// <see cref="MayAdopt"/>, so a record set while the read was in flight is not adopted twice.
    /// </summary>
    /// <param name="wornRow">The Glasses row Glamourer reports (0 = none), or null if unreadable.</param>
    internal static Adoption EvaluateAdoption(bool featureOn, bool recorded, bool ourModelDrawn, long? msSinceOurRemoval,
                                              ulong? wornRow, ulong ourItemId)
    {
        if (!MayAdopt(featureOn, recorded, ourModelDrawn, msSinceOurRemoval)) return Adoption.NotEligible;
        if (wornRow is not { } worn) return Adoption.Unreadable;
        return worn == ourItemId ? Adoption.Adopt : Adoption.NotOurs;
    }

    /// <summary>
    /// When the removal grace is the ONLY thing refusing a take-over: the delay until it ends, plus a margin. Null
    /// otherwise — nothing to re-check.
    /// </summary>
    internal static int? GraceRecheckDelayMs(bool featureOn, bool recorded, bool ourModelDrawn, long? msSinceOurRemoval)
    {
        if (!featureOn || recorded || !ourModelDrawn || !InRemovalGrace(msSinceOurRemoval)) return null;
        return (int)(CarrierDecisions.RemovalGraceMs - msSinceOurRemoval!.Value) + GraceRecheckMarginMs;
    }

    /// <summary>Past the grace's end before the re-check looks again.</summary>
    internal const int GraceRecheckMarginMs = 250;
}
