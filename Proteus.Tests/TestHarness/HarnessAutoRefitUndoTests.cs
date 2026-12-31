using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// The worn-refit undo (<c>POST /actions/auto-refit {"refitWornUndo":true,"mod":…}</c>, #122): one worn mod, backed up
/// first, never a mod Proteus made, never with refitWornNow.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public sealed class HarnessAutoRefitUndoTests : IDisposable
{
    private readonly HarnessFixture fx = new(HarnessFixture.FastTimings with { AutoRefitNowWait = TimeSpan.FromMilliseconds(1500) });

    public void Dispose() => fx.Dispose();

    private string Worn(string dir = "Sarelle")
    {
        string root = fx.AddMod(dir);
        fx.Game.WornFrom.Add(dir);
        fx.Game.Permanent[dir] = new PermanentSetting(true, 0);
        fx.Game.PreferenceJson = "{\"BodyDir\":\"Rue\",\"SwitchedOn\":[\"Sarelle|Top Size\",\"Other|Top Size\"],\"Declined\":[]}";
        Directory.CreateDirectory(Path.Combine(root, "Proteus"));
        File.WriteAllText(Path.Combine(root, "Proteus", "bodyretarget.json"),
                          "{\"Group\":\"\",\"Options\":[{\"Group\":\"Top Size\",\"InAuthorGroup\":true,\"Name\":\"Tre S\","
                          + $"\"GamePath\":\"{FakeGame.RefitTopPath}\",\"File\":\"Body Retarget/Tre S/top.mdl\",\"Auto\":true}}]}}");
        return root;
    }

    private Task<(int Status, JsonElement Body)> Undo(string mod = "Sarelle")
        => fx.Post("/actions/auto-refit", $"{{\"refitWornUndo\":true,\"mod\":\"{mod}\"}}");

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-5")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    public async Task RefitWornUndo_BacksUpThenUndoes_OnlyThatMod()
    {
        Worn();
        Worn("Other");
        var (status, body) = await Undo();
        Assert.Equal(202, status);
        var job = await fx.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind);
        Assert.Equal(["Sarelle"], fx.Game.UndoAsked);
        var piece = Assert.Single(job.GetProperty("result").GetProperty("pieces").EnumerateArray());
        Assert.Equal(["Tre S"], piece.GetProperty("removed").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("_top", piece.GetProperty("slot").GetString());
        Assert.Equal(["Top Size"], piece.GetProperty("groupsBack").EnumerateArray().Select(e => e.GetString()));
        Assert.True(piece.GetProperty("declined").GetBoolean());
        Assert.NotNull(fx.Jobs.BackupOfJob(job.GetProperty("id").GetString()!));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public async Task RefitWornUndo_WithASlot_AsksForThatPieceAlone()
    {
        Worn();
        var (status, body) = await fx.Post("/actions/auto-refit", "{\"refitWornUndo\":true,\"mod\":\"Sarelle\",\"slot\":\"_top\"}");
        Assert.Equal(202, status);
        await fx.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal(["_top"], fx.Game.UndoSlots);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    public async Task RefitWornUndo_PutBackRestoresSettingAndPreference()
    {
        Worn();
        string before = fx.Game.PreferenceJson!;
        var (_, body) = await Undo();
        await fx.WaitJob(body.GetProperty("job").GetString()!);
        Assert.NotEqual(before, fx.Game.PreferenceJson);
        var (_, putBack) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("restored", putBack.GetProperty("autoRefit").GetProperty("preference").GetString());
        Assert.Equal(before, fx.Game.PreferenceJson);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    public async Task RefitWornUndo_RefusedWhileBusy_409()
    {
        Worn();
        fx.Game.Activity = new Proteus.Services.AutoRefitWatcher.ActivitySnapshot(true, 1, false, false);
        var (status, body) = await Undo();
        Assert.Equal(409, status);
        Assert.Equal("auto-refit-busy", Code(body));
        Assert.Empty(fx.Game.UndoAsked);
        fx.Game.Activity = default;
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    public async Task RefitWornUndo_NothingToUndo_IsNothingUndone()
    {
        string root = Worn();
        File.Delete(Path.Combine(root, "Proteus", "bodyretarget.json"));   // nothing of auto refit's in the mod
        var (_, body) = await Undo();
        var job = await fx.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("nothing-undone", job.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    public async Task RefitWornUndo_RefusedWhileUndoCannotStart_WritesNothing()
    {
        Worn();
        fx.Game.UndoCanStart = false;
        var (status, body) = await Undo();
        Assert.Equal(202, status);
        var job = await fx.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("auto-refit-undoing", job.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    [InlineData("{\"refitWornUndo\":true,\"refitWornNow\":true,\"mod\":\"Sarelle\"}")]
    [InlineData("{\"refitWornUndo\":false,\"mod\":\"Sarelle\"}")]
    [InlineData("{\"refitWornUndo\":true}")]
    [InlineData("{\"refitWornUndo\":true,\"mod\":\"Sarelle\",\"enabled\":true}")]
    [InlineData("{\"refitWornUndo\":true,\"mod\":\"Sarelle\",\"slot\":\"_hat\"}")]
    [InlineData("{\"refitWornNow\":true,\"mod\":\"Sarelle\",\"slot\":\"_top\"}")]
    public async Task RefitWornUndo_BadFields_400(string json)
    {
        Worn();
        var (status, _) = await fx.Post("/actions/auto-refit", json);
        Assert.Equal(400, status);
        Assert.Empty(fx.Game.UndoAsked);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-43")]
    public async Task RefitWornUndo_ProteusMadeMod_Is409ProteusMadeMod()
    {
        Worn("Proteus Gear");
        fx.Game.ProteusMade.Add("Proteus Gear");
        var (status, body) = await Undo("Proteus Gear");
        Assert.Equal(409, status);
        Assert.Equal("proteus-made-mod", Code(body));
        Assert.Empty(fx.Game.UndoAsked);
    }
}
