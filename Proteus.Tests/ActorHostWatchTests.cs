using System;
using System.Collections.Generic;
using Proteus.Services;
using Proteus.Services.ActorHost;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The watch's binding-set comparison: a piece bound while already worn adds its mods to the actor's live set, and a
/// removal takes them away, so AutoRefreshTick can rebuild without waiting for a gear slot to change.
/// </summary>
public class ActorHostWatchTests
{
    private static GearBinding Binding(string slot, ulong itemId, string mod) => new()
    {
        Slot = slot,
        ItemId = itemId,
        Mods = { new ProteusModBinding { ModDirectory = mod, Enabled = true } },
    };

    [Fact]
    public void WornFeetBinding_AddedOrRemoved_ChangesTheLiveBoundModSet()
    {
        var worn = new Dictionary<string, ulong> { ["Body"] = 52419, ["Feet"] = 49391 };
        var body = Binding("Body", 52419, "Cosmic Explorer Casual Entourage ver.Proteus");
        var feet = Binding("Feet", 49391, "Solona's Stockings - for Proteus");

        var before = ActorScopeProbe.MatchingModDirectories(worn, [body]);
        var after = ActorScopeProbe.MatchingModDirectories(worn, [body, feet]);

        Assert.Equal(["Cosmic Explorer Casual Entourage ver.Proteus"], before);
        Assert.Equal(["Cosmic Explorer Casual Entourage ver.Proteus", "Solona's Stockings - for Proteus"], after);
        Assert.False(ActorHostPublisher.SameBoundMods(before, after));
        Assert.False(ActorHostPublisher.SameBoundMods(after, before));
        Assert.True(ActorHostPublisher.SameBoundMods(before, [before[0]]));
    }

    [Fact]
    public void SameBoundMods_IgnoresOrderAndCase_ButDetectsAnyChange()
    {
        Assert.True(ActorHostPublisher.SameBoundMods(["A", "b"], ["B", "a"]));
        Assert.True(ActorHostPublisher.SameBoundMods(["A", "A"], ["a"]));
        Assert.False(ActorHostPublisher.SameBoundMods(["A"], ["A", "B"]));
        Assert.False(ActorHostPublisher.SameBoundMods(["A"], ["B"]));
    }

    [Fact]
    public void UnrelatedBinding_DoesNotChangeThisActorsSet()
    {
        var worn = new Dictionary<string, ulong> { ["Body"] = 52419 };
        var body = Binding("Body", 52419, "Cosmic Explorer Casual Entourage ver.Proteus");
        var unrelated = Binding("Feet", 99999, "Some Other Mod");

        var before = ActorScopeProbe.MatchingModDirectories(worn, [body]);
        var after = ActorScopeProbe.MatchingModDirectories(worn, [body, unrelated]);

        Assert.True(ActorHostPublisher.SameBoundMods(before, after));
    }
}
