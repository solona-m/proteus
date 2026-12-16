using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>The harness's old Bibo skin route and <c>/state.oldBiboSkin</c> (plan old-bibo-skin, AC-8).</summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessOldBiboSkinTests : IDisposable
{
    private readonly HarnessFixture f = new();
    public void Dispose() => f.Dispose();

    private async Task<(int Status, string Code)> Error(string path, string json)
    {
        var (status, b) = await f.Post(path, json);
        return (status, b.ValueKind == JsonValueKind.Object && b.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString()! : "");
    }

    [Fact] // [AC-old-bibo-skin-8]
    public async Task Route_validates_starts_and_answers_busy()
    {
        Assert.Contains(HarnessRouter.Routes, r => r == ("POST", "/actions/old-bibo-skin"));
        var (getStatus, _) = await f.Get("/actions/old-bibo-skin");
        Assert.Equal(405, getStatus);

        var (status, b) = await f.Post("/actions/old-bibo-skin", """{"enabled":true}""");
        Assert.Equal(200, status);
        Assert.True(b.GetProperty("enabled").GetBoolean());
        Assert.True(f.Game.OldBiboSkinEnabled);

        (status, _) = await f.Post("/actions/old-bibo-skin", """{"undoWorn":true,"decline":false}""");
        Assert.Equal(202, status);
        (status, _) = await f.Post("/actions/old-bibo-skin", """{"fixWornNow":true}""");
        Assert.Equal(202, status);
        Assert.Equal([(true, false), (false, true)], f.Game.OldBiboSkinRuns);
        Assert.Contains(f.Game.Order, o => o == "StartOldBiboSkinRun@framework");

        // One walk for both: busy either way.
        f.Game.VariantRepointBusy = true;
        Assert.Equal((409, "busy"), await Error("/actions/old-bibo-skin", """{"fixWornNow":true}"""));
        Assert.Equal((409, "busy"), await Error("/actions/variant-repoint", """{"repointWornNow":true}"""));
        f.Game.VariantRepointBusy = false;
        f.Game.VariantRepointOthersBusy = true;
        Assert.Equal((409, "busy"), await Error("/actions/old-bibo-skin", """{"undoWorn":true}"""));
        f.Game.VariantRepointOthersBusy = false;

        foreach (var bad in new[]
        {
            "{}", """{"undo":"all"}""", """{"decline":false}""", """{"undoWorn":true,"fixWornNow":true}""",
            """{"enabled":"yes"}""", """{"undoWorn":false}""", """{"fixWornNow":false}""", """{"undoWorn":true,"decline":"no"}""",
        })
            Assert.Equal((400, "invalid-field"), await Error("/actions/old-bibo-skin", bad));
        Assert.Equal((400, "bad-json"), await Error("/actions/old-bibo-skin", "{not json"));
        Assert.Equal(2, f.Game.OldBiboSkinRuns.Count);
    }

    [Fact] // [AC-old-bibo-skin-8]
    public async Task State_reports_the_old_bibo_skin_block()
    {
        var vote = new OldBiboSkinFit.Vote(0.98f, 0.003f, 0.91f, 0.01f, 828, "worn");
        f.Game.OldBiboSkinView = new VariantRepointWatcher.OldBiboView(
            Enabled: true, Waiting: "none", AwaitingRedraw: true,
            Renamed: [new("Old Top", "chara/equipment/e6109/model/c0201e6109_top.mdl",
                          ["chara/equipment/e6109/model/c0201e6109_top.mdl"],
                          [("/mt_c0201b0001_b.mtrl", "/mt_c0201b0001_bibo.mtrl",
                            new OldBiboSkinPlan.Served("chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_bibo.mtrl",
                                                       "Bibo+", "E:/Mods/Bibo+/skin/bibo.mtrl"))], vote)],
            Left: [new("Gen3 Top", "top.mdl", "not-bibo-layout", vote with { Bibo = 0.1f })],
            LastRun: new("undo-worn", 1, 1, 1, 0, 0, true, true, DateTime.UtcNow));
        var (status, b) = await f.Get("/state");
        Assert.Equal(200, status);
        var block = b.GetProperty("oldBiboSkin");
        Assert.True(block.GetProperty("enabled").GetBoolean());
        Assert.True(block.GetProperty("awaitingRedraw").GetBoolean());
        var renamed = block.GetProperty("renamed")[0];
        Assert.Equal("Old Top", renamed.GetProperty("modDir").GetString());
        var name = renamed.GetProperty("names")[0];
        Assert.Equal("/mt_c0201b0001_bibo.mtrl", name.GetProperty("to").GetString());
        var served = name.GetProperty("served");
        Assert.Equal("Bibo+", served.GetProperty("modDir").GetString());
        Assert.Equal("skin/bibo.mtrl", served.GetProperty("file").GetString());   // never a full path
        Assert.Equal(0.91, renamed.GetProperty("vote").GetProperty("bibo").GetDouble(), 3);
        Assert.Equal("not-bibo-layout", block.GetProperty("left")[0].GetProperty("reason").GetString());
        Assert.Equal("undo-worn", block.GetProperty("lastRun").GetProperty("kind").GetString());
        Assert.Equal(1, block.GetProperty("lastRun").GetProperty("restored").GetInt32());
    }

    [Fact] // [AC-old-bibo-skin-8]
    public void Auto_writers_list_names_it()
    {
        var adapter = System.IO.File.ReadAllText(OldBiboSkinStageTests.SourcePath("Proteus/TestHarness/GameHarnessAdapter.cs"));
        Assert.Contains("if (config.AutoOldBiboSkin) on.Add(\"old Bibo skin\");", adapter);
        Assert.Equal("skin/bibo.mtrl", HarnessRouter.InsideMod("E:\\Mods\\Bibo+\\skin\\bibo.mtrl", "Bibo+"));
        Assert.Equal("bibo.mtrl", HarnessRouter.InsideMod("E:\\Elsewhere\\bibo.mtrl", "Bibo+"));
        Assert.Equal("bibo.mtrl", HarnessRouter.InsideMod("E:\\Elsewhere\\bibo.mtrl", null));
    }
}
