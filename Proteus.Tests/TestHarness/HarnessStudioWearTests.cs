using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Proteus.Interop;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary><c>studio-open</c> with <c>wear</c>: the player's click in the Studio's model list, its setting and slot recorded.</summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessStudioWearTests : IDisposable
{
    private readonly HarnessFixture f = new();
    private readonly FakeStudio studio;

    public HarnessStudioWearTests()
    {
        studio = f.Game.UseStudio();
        f.AddMod();
    }

    public void Dispose() => f.Dispose();

    private Task<(int Status, System.Text.Json.JsonElement Body)> Open(string wear)
        => f.Post("/actions/studio-open", $$"""{"mod":"outfit","model":"chara/model/top.mdl"{{wear}}}""");

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-11")]
    public async Task A_plain_open_wears_nothing()
    {
        Assert.Equal(200, (await Open("")).Status);
        Assert.Equal(200, (await f.Post("/actions/put-back", "{}")).Status);
        Assert.Equal(200, (await Open(",\"wear\":false")).Status);
        Assert.DoesNotContain(nameof(FakeStudio.Wear), f.Game.Calls.Select(c => c.Member));
        Assert.Equal(400, (await f.Post("/actions/studio-open", """{"mod":"outfit","model":"x.mdl","wear":1}""")).Status);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-9")]
    public async Task Wearing_a_pick_is_undone_by_put_back()
    {
        var was = new PermanentSetting(false, 3, new Dictionary<string, List<string>> { ["Size"] = ["M"] }, true);
        f.Game.Permanent["Outfit"] = was;
        var worn = f.Game.Gear["Body"];
        studio.WearEquips = ("Body", 4242);
        studio.OnWear = () => f.Game.Permanent["Outfit"] = new PermanentSetting(true, 3, new Dictionary<string, List<string>> { ["Size"] = ["L"] }, true);

        var (status, body) = await Open(",\"wear\":true");
        Assert.Equal(200, status);
        Assert.True(body.GetProperty("wear").GetProperty("showing").GetBoolean());
        Assert.Equal([null], studio.WearAnswers);
        Assert.NotEqual(worn, f.Game.Gear["Body"]);

        await f.Post("/actions/put-back", "{}");
        Assert.Equal(was, f.Game.Permanent["Outfit"]);
        Assert.Equal(worn, f.Game.Gear["Body"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-12")]
    [Trait("Plan", "EDGE-studio-wear-option-7")]
    public async Task A_held_mod_is_refused_before_anything_opens()
    {
        f.Game.Temporary[(f.Game.Collection!.Value, "Outfit")] = new PenumbraBridge.TemporaryHold(true, false, "Glamourer", true, 0);
        var (status, body) = await Open(",\"wear\":true");
        Assert.Equal(409, status);
        Assert.Equal("held", body.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(studio.Opens);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-9")]
    public async Task A_refused_open_leaves_nothing_recorded()
    {
        studio.OpenRefusal = new StudioRefusal(409, "studio-busy", "busy");
        Assert.Equal(409, (await Open(",\"wear\":true")).Status);
        Assert.False(f.Changes.Bindings.HasRecord);
        Assert.False(f.Changes.HasStudioSession);
    }
}
