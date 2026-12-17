using System;
using System.Collections.Generic;
using Proteus.Interop;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The player's collection when Penumbra's object lookup rejects the player (CN/KR/TC names): the pure resolution, the
/// draw-object answer's guards, and when the collection counts as changed.
/// </summary>
public class PlayerCollectionResolverTests
{
    private const nint Player = 0x1000, Draw = 0x2000, Other = 0x3000;
    private static readonly Guid DefaultId = Guid.NewGuid(), X = Guid.NewGuid(), Y = Guid.NewGuid();

    private static (bool, bool, (Guid, string)) P4(bool valid, bool individual = false, Guid? id = null)
        => (valid, individual, (id ?? DefaultId, "Default"));

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-1")]
    public void Invalid_p4_uses_the_published_drawn_collection()   // [AC-cn-player-collection-1]
    {
        var r = PlayerCollectionResolver.Resolve(P4(false), new DrawnCollectionAnswer(Player, X, "x"));
        Assert.Equal((X, "x"), r);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-2")]
    public void Discovery_sees_mods_for_a_rejected_player()   // [AC-cn-player-collection-2]
    {
        var coll = PlayerCollectionResolver.Resolve(P4(false), new DrawnCollectionAnswer(Player, X, "x"))?.Id;
        var cache = new SidecarCache(_ => new SidecarStamp(1, 2), _ => "{}", () => 0);
        var inputs = new SidecarDiscoveryService.DiscoveryInputs(
            @"C:\mods", new Dictionary<string, string> { ["Stockings"] = "Stockings" }, coll,
            (c, _) => c == X ? SidecarDiscoveryService.SettingsAnswer.Of(true, 0) : SidecarDiscoveryService.SettingsAnswer.NotConfigured,
            cache, (_, _) => new SidecarDiscoveryService.DiscoveryRead(new ProteusMetadata(), false, 1));
        var found = SidecarDiscoveryService.DiscoverCore(inputs, true, out var complete);
        Assert.True(complete);
        Assert.Equal("Stockings", Assert.Single(found).ModDirectory);

        // Before the fix: no collection, so nothing and incomplete (what made the import say "enable it manually").
        var none = SidecarDiscoveryService.DiscoverCore(inputs with { CollectionId = PlayerCollectionResolver.Resolve(P4(false), null)?.Id },
                                                        true, out var completeBefore);
        Assert.Empty(none);
        Assert.False(completeBefore);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-3")]
    public void Valid_p4_returns_effective_unchanged()   // [AC-cn-player-collection-3]
    {
        var published = new DrawnCollectionAnswer(Player, X, "x");
        Assert.Equal((DefaultId, "Default"), PlayerCollectionResolver.Resolve(P4(true), published));
        Assert.Equal((Y, "Default"), PlayerCollectionResolver.Resolve(P4(true, individual: true, id: Y), published));
        Assert.Equal((Y, "Default"), PlayerCollectionResolver.Resolve(P4(true, id: Y), null));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-13")]
    public void Invalid_p4_without_published_is_null()   // [EDGE-cn-player-collection-13]
        => Assert.Null(PlayerCollectionResolver.Resolve(P4(false), null));

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-9")]
    public void Ask_rejects_mismatch_empty_and_throw()   // [AC-cn-player-collection-9]
    {
        Assert.Equal(DrawnOutcome.GameObjectMismatch, PlayerCollectionResolver.Ask(Player, Draw, _ => (Other, (X, "x"))).Outcome);
        Assert.Null(PlayerCollectionResolver.Ask(Player, Draw, _ => (Other, (X, "x"))).Answer);
        Assert.Equal(DrawnOutcome.EmptyId, PlayerCollectionResolver.Ask(Player, Draw, _ => (Player, (Guid.Empty, "None"))).Outcome);
        Assert.Null(PlayerCollectionResolver.Ask(Player, Draw, _ => (Player, (Guid.Empty, "None"))).Answer);
        Assert.Equal(DrawnOutcome.Threw, PlayerCollectionResolver.Ask(Player, Draw, _ => throw new InvalidOperationException()).Outcome);
        Assert.Equal(DrawnOutcome.NoPlayer, PlayerCollectionResolver.Ask(0, Draw, _ => (0, (X, "x"))).Outcome);
        Assert.Equal(DrawnOutcome.NoDrawObject, PlayerCollectionResolver.Ask(Player, 0, _ => (Player, (X, "x"))).Outcome);

        nint asked = 0;
        var ok = PlayerCollectionResolver.Ask(Player, Draw, d => { asked = d; return (Player, (X, "x")); });
        Assert.Equal(DrawnOutcome.Ok, ok.Outcome);
        Assert.Equal(new DrawnCollectionAnswer(Player, X, "x"), ok.Answer);
        Assert.Equal(Draw, asked);
        Assert.Equal("game-object-mismatch", PlayerCollectionResolver.Word(DrawnOutcome.GameObjectMismatch));
        Assert.Equal("p4-failed", PlayerCollectionResolver.Word(DrawnOutcome.P4Failed));
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-5")]
    [Trait("Plan", "EDGE-cn-player-collection-16")]
    public void Change_watch_first_id_raises()   // [AC-cn-player-collection-5] [EDGE-cn-player-collection-16]
    {
        var c = new PlayerCollectionChange();
        Assert.True(c.Note(X, fromWatch: true));
        Assert.True(c.Note(Y, fromWatch: true));
        Assert.False(c.Note(Y, fromWatch: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-10")]
    public void Change_rules()   // [EDGE-cn-player-collection-10]
    {
        var c = new PlayerCollectionChange();
        Assert.False(c.Note(null, false));
        Assert.False(c.Note(X, fromWatch: false));   // a redraw's first id: silent, as before
        Assert.False(c.Note(null, true));            // logout: no raise, X not forgotten
        Assert.False(c.Note(X, true));               // back to the same id
        Assert.True(c.Note(Y, false));               // a different id
        Assert.True(c.Note(X, true));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-7")]
    public void Forget_makes_the_watch_republish_raise_once()   // [EDGE-cn-player-collection-7]
    {
        var c = new PlayerCollectionChange();
        Assert.True(c.Note(X, fromWatch: true));
        c.Forget();                                 // Penumbra went away
        Assert.False(c.Note(null, true));
        Assert.True(c.Note(X, fromWatch: true));    // the same id, published again once Penumbra is back
        Assert.False(c.Note(X, fromWatch: true));
        c.Forget();
        Assert.False(c.Note(X, fromWatch: false));  // a redraw's first id stays silent
    }
}
