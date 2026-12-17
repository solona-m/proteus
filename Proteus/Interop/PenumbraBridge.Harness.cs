#if PROTEUS_TEST_HARNESS
using System;

namespace Proteus.Interop;

/// <summary>
/// What Penumbra answers about the local player's collection, both ways, for the harness's <c>/state</c>: ids only.
/// </summary>
/// <param name="ObjectValid">Penumbra's object lookup identified the player; null when it failed or there is no player.</param>
/// <param name="EffectiveId">The object lookup's collection.</param>
/// <param name="DrawnId">The collection Penumbra drew the player with; only when <paramref name="Outcome"/> is "ok".</param>
/// <param name="Outcome">The drawn answer's outcome word (<see cref="PlayerCollectionResolver.Word"/>).</param>
/// <param name="FallbackId">What the watch has published (null for every player Penumbra identifies).</param>
internal sealed record DrawnCollectionProbe(bool? ObjectValid, bool? IndividualSet, Guid? EffectiveId, Guid? DrawnId,
                                            string Outcome, Guid? FallbackId);

public partial class PenumbraBridge
{
    /// <summary>
    /// Ask both of Penumbra's answers now, whatever the object lookup says, so QA on a character Penumbra identifies can
    /// check the drawn answer agrees. Read-only: never touches the watch. Framework thread only.
    /// </summary>
    internal DrawnCollectionProbe ProbeDrawnCollection()
    {
        var fallback = drawnWatch?.Published?.Id;
        if (!IsAvailable) return new(null, null, null, null, PlayerCollectionResolver.Word(DrawnOutcome.Unavailable), fallback);
        if (framework == null || !framework.IsInFrameworkUpdateThread)
            return new(null, null, null, null, PlayerCollectionResolver.Word(DrawnOutcome.OffThread), fallback);
        var (player, draw, _) = ReadLocalPlayerDraw();
        if (player == 0) return new(null, null, null, null, PlayerCollectionResolver.Word(DrawnOutcome.NoPlayer), fallback);
        var p4 = AskPlayerObjectQuiet();
        var (outcome, answer) = PlayerCollectionResolver.Ask(player, draw, d => getDrawObjectInfo.Invoke(d));
        return new(p4?.ObjectValid, p4?.IndividualSet, p4?.Effective.Id, answer?.Id, PlayerCollectionResolver.Word(outcome), fallback);
    }
}
#endif
