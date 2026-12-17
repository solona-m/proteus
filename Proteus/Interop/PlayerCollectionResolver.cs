using System;

namespace Proteus.Interop;

/// <summary>What asking Penumbra for the collection it drew the local player with came to.</summary>
internal enum DrawnOutcome { Ok, NoPlayer, NoDrawObject, GameObjectMismatch, EmptyId, Threw, Unavailable, OffThread, P4Failed }

/// <summary>
/// The collection Penumbra drew the local player with, as its draw-object answer gave it, for the player at
/// <see cref="Player"/>. Immutable, so a reader on any thread sees all of it or none.
/// </summary>
internal sealed record DrawnCollectionAnswer(nint Player, Guid Id, string Name);

/// <summary>
/// The local player's collection when Penumbra's object lookup rejects the player. Penumbra's API checks a player's name
/// against the global client's naming rule (two parts, each starting A–Z), so a Chinese, Korean or Traditional-Chinese
/// name is "not a valid object" there, while Penumbra still draws the character through its own unchecked lookup. Its
/// draw-object answer says which collection that was. Pure: no game, no Dalamud.
/// </summary>
internal static class PlayerCollectionResolver
{
    public static string Word(DrawnOutcome o) => o switch
    {
        DrawnOutcome.Ok                 => "ok",
        DrawnOutcome.NoPlayer           => "no-player",
        DrawnOutcome.NoDrawObject       => "no-draw-object",
        DrawnOutcome.GameObjectMismatch => "game-object-mismatch",
        DrawnOutcome.EmptyId            => "empty-id",
        DrawnOutcome.Threw              => "threw",
        DrawnOutcome.Unavailable        => "unavailable",
        DrawnOutcome.OffThread          => "off-thread",
        DrawnOutcome.P4Failed           => "p4-failed",
        _                               => o.ToString(),
    };

    /// <summary>
    /// The player's collection: Penumbra's object answer when it identified the player (exactly as before), otherwise
    /// the drawn collection the watch published, otherwise none.
    /// </summary>
    public static (Guid Id, string Name)? Resolve((bool ObjectValid, bool IndividualSet, (Guid Id, string Name) Effective) p4,
                                                  DrawnCollectionAnswer? published)
        => p4.ObjectValid ? p4.Effective
         : published is { } a ? (a.Id, a.Name)
         : null;

    /// <summary>
    /// Ask Penumbra which collection it drew <paramref name="drawObject"/> with. Only an answer about
    /// <paramref name="player"/> itself, naming a real collection, is accepted: Penumbra answers for the last game object
    /// it saw when it does not know the draw object, and "None" is the empty id.
    /// </summary>
    public static (DrawnOutcome Outcome, DrawnCollectionAnswer? Answer) Ask(
        nint player, nint drawObject, Func<nint, (nint GameObject, (Guid Id, string Name) Collection)> gate)
    {
        if (player == 0) return (DrawnOutcome.NoPlayer, null);
        if (drawObject == 0) return (DrawnOutcome.NoDrawObject, null);
        (nint GameObject, (Guid Id, string Name) Collection) r;
        try { r = gate(drawObject); }
        catch (Exception) { return (DrawnOutcome.Threw, null); }
        if (r.GameObject != player) return (DrawnOutcome.GameObjectMismatch, null);
        if (r.Collection.Id == Guid.Empty) return (DrawnOutcome.EmptyId, null);
        return (DrawnOutcome.Ok, new DrawnCollectionAnswer(player, r.Collection.Id, r.Collection.Name ?? ""));
    }
}

/// <summary>
/// When the player's collection counts as changed. A first id seen on a redraw is silent (as it always was); a first id
/// the watch publishes is a change, because before it the player had no collection at all and everything waiting on one
/// must start. Framework thread only: Penumbra raises its redraw event from its own framework update, and the watch runs
/// in Proteus's.
/// </summary>
internal sealed class PlayerCollectionChange
{
    private Guid? last;

    public bool Note(Guid? current, bool fromWatch)
    {
        if (current is not { } id) return false;
        if (last == id) return false;
        bool first = last == null;
        last = id;
        return !first || fromWatch;
    }

    /// <summary>
    /// Penumbra went away: its next answer is a first one again, so the watch's re-publish (which comes after Penumbra's
    /// ready event found no collection for a rejected player) raises the event once.
    /// </summary>
    public void Forget() => last = null;
}
