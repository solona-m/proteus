using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Proteus.Services.Matcap;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// The harness's row-matcap reach (plan overlay-row-matcap AC-10): set and clear a sub-row's matcap through Proteus's own
/// sidecar save (one per overlay, put back on put-back), see it on <c>/sidecar</c>, and read each one's outcome on <c>/state</c>.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessShellMatcapTests : IDisposable
{
    private readonly HarnessFixture fx = new();

    public void Dispose() => fx.Dispose();

    private string SidecarMod(string dir = "Skin")
    {
        fx.AddMod(dir);
        fx.Game.PutSidecar(dir, (16, "#111111"), (17, "#222222"));
        return dir;
    }

    [Fact]
    public async Task SidecarEdit_SetsAndClearsMatcap_KeepsOne_PutBackRestores() // [AC-overlay-row-matcap-10]
    {
        var mod = SidecarMod();
        var original = File.ReadAllBytes(fx.Game.MetaPath(mod));

        var (status, body) = await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":16,\"matcap\":\"gold.png\"}}");
        Assert.Equal(200, status);
        Assert.Equal("gold.png", body.GetProperty("readBackMatcap").GetString());
        Assert.Equal("gold.png", body.GetProperty("matcapAfter").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("matcapBefore").ValueKind);
        // The colour is left as it was.
        Assert.Equal("#111111", body.GetProperty("readBack").GetString());

        // A second sub-row takes it: the first loses it (one per overlay), and the move is reported.
        (status, body) = await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":5,\"sub\":\"B\",\"matcap\":\"silver.png\"}}");
        Assert.Equal(200, status);
        Assert.Equal("16A", body.GetProperty("matcapBefore").GetString());
        Assert.Equal("16A", body.GetProperty("moved").GetString());
        var meta = fx.Game.DiscoverEntry(mod)!.Metadata;
        Assert.Equal(new ShellMatcapPick(5, false, "silver.png"), ShellMatcap.Pick(meta.ColorTableRows));
        Assert.Null(meta.ColorTableRows!.Single(r => r.Row == 16).SubRowA!.Matcap);

        // "" clears it (the contract's form), and so does null.
        (status, body) = await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":5,\"sub\":\"B\",\"matcap\":\"\"}}");
        Assert.Equal(200, status);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("readBackMatcap").ValueKind);
        Assert.Null(ShellMatcap.Pick(fx.Game.DiscoverEntry(mod)!.Metadata.ColorTableRows));
        await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":5,\"sub\":\"B\",\"matcap\":\"silver.png\"}}");
        (status, _) = await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":5,\"sub\":\"B\",\"matcap\":null}}");
        Assert.Equal(200, status);
        Assert.Null(ShellMatcap.Pick(fx.Game.DiscoverEntry(mod)!.Metadata.ColorTableRows));

        // Put-back restores the file as it was before the first edit.
        await fx.Post("/actions/put-back", "{}");
        Assert.Equal(original, File.ReadAllBytes(fx.Game.MetaPath(mod)));
    }

    [Fact]
    public async Task SidecarEdit_MatcapOnAnUncolouredRow_AddsTheRow() // [AC-overlay-row-matcap-10]
    {
        var mod = SidecarMod();
        var (status, _) = await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":5,\"matcap\":\"gold.png\"}}");
        Assert.Equal(200, status);
        Assert.Equal(new ShellMatcapPick(5, true, "gold.png"), ShellMatcap.Pick(fx.Game.DiscoverEntry(mod)!.Metadata.ColorTableRows));
        // A colour still needs the row to exist.
        var (s2, b2) = await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":9,\"diffuse\":\"#123456\"}}");
        Assert.Equal((404, "row-not-found"), (s2, b2.GetProperty("error").GetProperty("code").GetString()));
    }

    [Theory]
    [InlineData("{\"mod\":\"Skin\",\"row\":16,\"matcap\":\"..\\\\..\\\\x.png\"}")]   // traversal
    [InlineData("{\"mod\":\"Skin\",\"row\":16,\"matcap\":\"C:\\\\x.png\"}")]         // rooted
    [InlineData("{\"mod\":\"Skin\",\"row\":16,\"matcap\":\"a/b.png\"}")]              // separator
    [InlineData("{\"mod\":\"Skin\",\"row\":16,\"matcap\":\"x.jpg\"}")]                // type
    [InlineData("{\"mod\":\"Skin\",\"row\":16,\"matcap\":3}")]                        // not a name
    [InlineData("{\"mod\":\"Skin\",\"row\":16}")]                                     // neither field
    [InlineData("{\"mod\":\"Skin\",\"row\":17,\"matcap\":\"gold.png\"}")]            // past the sixteen row pairs
    public async Task SidecarEdit_RejectsBadName_AndNeitherField(string json) // [AC-overlay-row-matcap-10] [EDGE-overlay-row-matcap-7]
    {
        SidecarMod();
        var (status, body) = await fx.Post("/actions/sidecar-edit", json);
        Assert.Equal(400, status);
        Assert.Equal("invalid-field", body.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, fx.Game.Saves);
    }

    [Fact]
    public async Task SidecarView_ListsMatcapAB() // [AC-overlay-row-matcap-10]
    {
        var mod = SidecarMod();
        await fx.Post("/actions/sidecar-edit", $"{{\"mod\":\"{mod}\",\"row\":16,\"sub\":\"B\",\"matcap\":\"gold.png\"}}");
        var (status, body) = await fx.Get($"/sidecar?mod={mod}&row=16");
        Assert.Equal(200, status);
        var row = Assert.Single(body.GetProperty("rows").EnumerateArray());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row.GetProperty("matcapA").ValueKind);
        Assert.Equal("gold.png", row.GetProperty("matcapB").GetString());
    }

    [Fact]
    public async Task State_ListsShellMatcapOutcomes() // [AC-overlay-row-matcap-10]
    {
        fx.Game.ShellMatcapsValue.Add(new ShellMatcapOutcome("Skin", "G", "O", 3, "A", "gold.png", ShellMatcapStatus.Drawn, 400, 300, 12));
        var (_, state) = await fx.Get("/state");
        var m = Assert.Single(state.GetProperty("shellMatcaps").EnumerateArray());
        Assert.Equal("Skin", m.GetProperty("mod").GetString());
        Assert.Equal(3, m.GetProperty("row").GetInt32());
        Assert.Equal("A", m.GetProperty("sub").GetString());
        Assert.Equal("gold.png", m.GetProperty("image").GetString());
        Assert.Equal("drawn", m.GetProperty("status").GetString());
        Assert.Equal((400, 300, 12), (m.GetProperty("rowTexels").GetInt32(), m.GetProperty("cutTexels").GetInt32(),
                                      m.GetProperty("triangles").GetInt32()));
    }
}
