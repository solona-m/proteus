using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The M0 actor probe's pure parts: which bindings a character's worn gear matches, which characters are safe
/// single-collection candidates for the first publishing experiment, and how observations are rendered. The live IPC
/// read itself is exercised in game, not here.
/// </summary>
public class ActorScopeProbeTests
{
    private static GearBinding Binding(string slot, ulong itemId, params string[] mods) => new()
    {
        Slot = slot,
        ItemId = itemId,
        Mods = mods.Select(m => new ProteusModBinding { ModDirectory = m }).ToList(),
    };

    private static ActorScopeObservation Obs(
        int index, string name, Guid collection, bool objectValid = true, bool gearKnown = true,
        bool bound = true, bool settingsKnown = true, bool enabled = true, bool active = true,
        ulong bodyItem = 100, string? error = null)
    {
        var worn = gearKnown ? new[] { new ActorScopeWorn("Body", bodyItem) } : [];
        IReadOnlyList<ActorScopeBoundMod> mods = bound
            ? [new ActorScopeBoundMod("ModX", settingsKnown, enabled, active, "Bodysuit=Black")]
            : [];
        return new ActorScopeObservation(index, name, "PlayerCharacter", objectValid, false,
            collection, collection == Guid.Empty ? "" : "Coll", false, Guid.Empty, "",
            gearKnown, worn, mods, error);
    }

    [Fact]
    public void MatchingModDirectories_UsesWornSlotAndItemOnly_AndDeduplicates()
    {
        var bindings = new[]
        {
            Binding("Body", 100, "ModB", "ModA", " modA "),
            Binding("Body", 101, "ModC"),
            Binding("Head", 200, "ModD"),
            Binding("Body", 0, "ModZero"),
            Binding("Head", 200, " "),
        };
        var worn = new Dictionary<string, ulong>(StringComparer.Ordinal) { ["Body"] = 100, ["Head"] = 0 };

        var result = ActorScopeProbe.MatchingModDirectories(worn, bindings);

        Assert.Equal(["ModA", "ModB"], result);
    }

    [Fact]
    public void MatchingModDirectories_NoBoundGear_IsEmpty()
    {
        var bindings = new[] { Binding("Body", 100, "ModA"), Binding("Legs", 300, "ModB") };
        var worn = new Dictionary<string, ulong> { ["Body"] = 101, ["Legs"] = 0 };

        Assert.Empty(ActorScopeProbe.MatchingModDirectories(worn, bindings));
    }

    [Fact]
    public void Candidate_RequiresNonLocalUniqueValidGearWithActiveBoundOverlay()
    {
        var shared = Guid.NewGuid();
        var unique = Guid.NewGuid();
        var disabled = Guid.NewGuid();
        var noOverlay = Guid.NewGuid();
        var unknownSettings = Guid.NewGuid();
        var localUnique = Guid.NewGuid();
        var actors = new[]
        {
            Obs(0, "Local", shared, bound: false),
            Obs(7, "OtherShared", shared),
            Obs(8, "OtherUnique", unique),
            Obs(9, "Disabled", disabled, enabled: false),
            Obs(10, "NoOverlay", noOverlay, active: false),
            Obs(11, "Invalid", Guid.NewGuid(), objectValid: false),
            Obs(13, "NoGear", Guid.NewGuid(), gearKnown: false),
            Obs(14, "UnknownSettings", unknownSettings, settingsKnown: false),
        };
        var counts = ActorScopeProbe.CollectionCounts(actors);
        var localOnly = new[] { Obs(0, "LocalUnique", localUnique) };
        var localOnlyCounts = ActorScopeProbe.CollectionCounts(localOnly);

        Assert.Equal(2, counts[shared]);
        Assert.Equal(1, counts[unique]);
        Assert.False(ActorScopeProbe.IsCandidate(actors[0], counts));
        Assert.False(ActorScopeProbe.IsCandidate(actors[1], counts));
        Assert.True(ActorScopeProbe.IsCandidate(actors[2], counts));
        Assert.False(ActorScopeProbe.IsCandidate(actors[3], counts));
        Assert.False(ActorScopeProbe.IsCandidate(actors[4], counts));
        Assert.False(ActorScopeProbe.IsCandidate(actors[5], counts));
        Assert.False(ActorScopeProbe.IsCandidate(actors[6], counts));
        Assert.False(ActorScopeProbe.IsCandidate(actors[7], counts));
        Assert.False(ActorScopeProbe.IsCandidate(localOnly[0], localOnlyCounts));
    }

    [Fact]
    public void Format_ShowsCollectionsActorsAndOnlyRealCandidates()
    {
        var shared = Guid.NewGuid();
        var unique = Guid.NewGuid();
        var actors = new[]
        {
            Obs(7, "Other | Shared", shared, bound: true),
            Obs(0, "Local", shared, bound: false),
            Obs(8, "Target", unique, bodyItem: 4567),
            Obs(9, "Broken", Guid.NewGuid(), gearKnown: false, error: "GetState returned\nno state"),
        };

        var lines = ActorScopeProbe.Format(actors, bindingCount: 3);

        Assert.Equal("actor-scope: characters=4 bindings=3", lines[0]);
        Assert.StartsWith("actor-scope: collections ", lines[1]);
        Assert.Contains("Coll(" + shared.ToString("D") + ") x2", lines[1]);
        Assert.Contains("coll=Coll(" + shared.ToString("D") + ") shared=2", lines.Single(l => l.StartsWith("actor-scope: #7 ")));
        Assert.Contains("name=Other / Shared", lines.Single(l => l.StartsWith("actor-scope: #7 ")));
        Assert.Contains("candidate=no", lines.Single(l => l.StartsWith("actor-scope: #7 ")));
        Assert.Contains("candidate=no", lines.Single(l => l.StartsWith("actor-scope: #0 ")));
        var target = lines.Single(l => l.StartsWith("actor-scope: #8 "));
        Assert.Contains("gear=Body:4567", target);
        Assert.Contains("bound=ModX[on,overlay=yes,opts=Bodysuit=Black]", target);
        Assert.Contains("candidate=yes", target);
        var broken = lines.Single(l => l.StartsWith("actor-scope: #9 "));
        Assert.Contains("gear=-", broken);
        Assert.Contains("error=GetState returned no state", broken);
        Assert.DoesNotContain("\n", broken);
    }
}
