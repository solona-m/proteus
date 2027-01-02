using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.Services;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>The harness's show accessories route and <c>/state.showAccessories</c> (plan show-accessories, AC-9).</summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessShowAccessoriesTests : IDisposable
{
    private const string Route = "/actions/show-accessories";
    private readonly HarnessFixture f = new();
    public void Dispose() => f.Dispose();

    private async Task<(int Status, string Code)> Error(string json)
    {
        var (status, b) = await f.Post(Route, json);
        return (status, b.ValueKind == JsonValueKind.Object && b.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString()! : "");
    }

    [Fact] // [AC-show-accessories-9]
    public async Task Route_validates_starts_and_answers_busy()
    {
        Assert.Contains(HarnessRouter.Routes, r => r == ("POST", Route));
        Assert.Equal(405, (await f.Get(Route)).Item1);

        var (status, b) = await f.Post(Route, """{"enabled":true}""");
        Assert.Equal(200, status);
        Assert.True(b.GetProperty("enabled").GetBoolean());
        Assert.True(f.Game.ShowAccessoriesEnabled);

        Assert.Equal(202, (await f.Post(Route, """{"undoWorn":true,"decline":false}""")).Item1);
        Assert.Equal(202, (await f.Post(Route, """{"showWornNow":true}""")).Item1);
        Assert.Equal([(true, false), (false, true)], f.Game.ShowAccessoriesRuns);
        Assert.Contains("StartShowAccessoriesRun@framework", f.Game.Order);

        f.Game.VariantRepointBusy = true;
        Assert.Equal((409, "busy"), await Error("""{"showWornNow":true}"""));
        f.Game.VariantRepointBusy = false;
        f.Game.VariantRepointOthersBusy = true;
        Assert.Equal((409, "busy"), await Error("""{"enabled":false,"undoWorn":true}"""));
        Assert.True(f.Game.ShowAccessoriesEnabled);   // refused whole
        f.Game.VariantRepointOthersBusy = false;

        foreach (var bad in new[]
        {
            "{}", """{"undo":"all"}""", """{"decline":false}""", """{"undoWorn":true,"showWornNow":true}""", """{"enabled":"yes"}""",
            """{"undoWorn":false}""", """{"showWornNow":false}""", """{"undoWorn":true,"decline":"no"}""", """{"enabled":false,"showWornNow":1}""",
        })
            Assert.Equal((400, "invalid-field"), await Error(bad));
        Assert.Equal((400, "bad-json"), await Error("{not json"));
        Assert.Equal(2, f.Game.ShowAccessoriesRuns.Count);
        Assert.True(f.Game.ShowAccessoriesEnabled);
    }

    [Fact] // [AC-show-accessories-9]
    public async Task State_lists_shown_left_waiting_and_still_hidden()
    {
        f.Game.ShowAccessoriesView = new VariantRepointWatcher.ShowView(
            Enabled: true, AwaitingLoad: ["nek"], Shown: [new("Dress", "e0330 Body", true, false)],
            Left: [new("Dress", "e0330 Body", "wrs", "author-choice")], StillHidden: [("wrs", "gloves")],
            LastRun: new("undo-worn", 1, 0, 2, 1, 0, true, Reveal.InPlace, false, "running", AtUtc: DateTime.UtcNow));
        var (status, b) = await f.Get("/state");
        Assert.Equal(200, status);
        var block = b.GetProperty("showAccessories");
        Assert.True(block.GetProperty("enabled").GetBoolean());
        Assert.Equal("nek", block.GetProperty("awaitingLoad")[0].GetString());
        Assert.True(block.GetProperty("shown")[0].GetProperty("necklace").GetBoolean());
        Assert.Equal("author-choice", block.GetProperty("left")[0].GetProperty("reason").GetString());
        Assert.Equal("gloves", block.GetProperty("stillHidden")[0].GetProperty("by").GetString());
        var run = block.GetProperty("lastRun");
        Assert.Equal(("in-place", "running", false, 2), (run.GetProperty("reveal").GetString(), run.GetProperty("rehost").GetString(),
                                                         run.GetProperty("entrySeen").GetBoolean(), run.GetProperty("removed").GetInt32()));
    }

    [Fact] // [AC-show-accessories-9]
    public void Auto_writers_list_names_it()
        => Assert.Contains("if (config.AutoShowAccessories) on.Add(\"show accessories\");",
                           System.IO.File.ReadAllText(OldBiboSkinStageTests.SourcePath("Proteus/TestHarness/GameHarnessAdapter.cs")));
}
