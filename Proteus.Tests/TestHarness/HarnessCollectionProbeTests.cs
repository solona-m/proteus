using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.Interop;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary><c>/state.collectionProbe</c>: both of Penumbra's answers about the player's collection, ids only.</summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessCollectionProbeTests : IDisposable
{
    private readonly HarnessFixture f = new();
    public void Dispose() => f.Dispose();

    private static string ProteusFile(string relative, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "Proteus", relative));

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-7")]
    public async Task State_shows_collectionProbe_ids_only()   // [AC-cn-player-collection-7]
    {
        Guid eff = Guid.NewGuid(), drawn = Guid.NewGuid(), fallback = Guid.NewGuid();
        f.Game.CollectionProbe = new DrawnCollectionProbe(false, true, eff, drawn, "ok", fallback);
        var p = (await f.Get("/state")).Body.GetProperty("collectionProbe");
        Assert.False(p.GetProperty("objectValid").GetBoolean());
        Assert.True(p.GetProperty("individualSet").GetBoolean());
        Assert.Equal(eff, p.GetProperty("effectiveId").GetGuid());
        Assert.Equal(drawn, p.GetProperty("drawnId").GetGuid());
        Assert.Equal("ok", p.GetProperty("drawnOutcome").GetString());
        Assert.Equal(fallback, p.GetProperty("fallbackId").GetGuid());
        int fields = 0;
        foreach (var _ in p.EnumerateObject()) fields++;
        Assert.Equal(6, fields);

        f.Game.CollectionProbe = null;
        Assert.Equal(JsonValueKind.Null, (await f.Get("/state")).Body.GetProperty("collectionProbe").ValueKind);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-7")]
    public void Probe_is_harness_only()   // [AC-cn-player-collection-7]
    {
        Assert.StartsWith("#if PROTEUS_TEST_HARNESS", ProteusFile(Path.Combine("Interop", "PenumbraBridge.Harness.cs")));
        Assert.DoesNotContain("ProbeDrawnCollection", ProteusFile(Path.Combine("Interop", "PenumbraBridge.cs")));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-15")]
    public async Task Probe_never_publishes()   // [EDGE-cn-player-collection-15]
    {
        var src = ProteusFile(Path.Combine("Interop", "PenumbraBridge.Harness.cs"));
        Assert.DoesNotContain("published =", src);
        Assert.DoesNotContain(".Tick(", src);
        Assert.DoesNotContain("NoteCollection", src);
        Assert.DoesNotContain(".Reset(", src);

        // A Latin-named character: both answers agree, nothing published.
        var id = Guid.NewGuid();
        f.Game.CollectionProbe = new DrawnCollectionProbe(true, false, id, id, "ok", null);
        var p = (await f.Get("/state")).Body.GetProperty("collectionProbe");
        Assert.Equal(p.GetProperty("effectiveId").GetGuid(), p.GetProperty("drawnId").GetGuid());
        Assert.Equal(JsonValueKind.Null, p.GetProperty("fallbackId").ValueKind);
    }
}
