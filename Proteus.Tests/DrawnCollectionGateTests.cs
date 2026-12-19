using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Proteus.Interop.Ipc;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// P36, Penumbra's draw-object answer: registered as Proteus calls it and documented in docs/ipc-contract.md. That it
/// matches Penumbra.Api is <see cref="IpcContractTests"/>' Every_call_gate_matches_the_API.
/// </summary>
public class DrawnCollectionGateTests
{
    private static string Doc([CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "docs", "ipc-contract.md")).Replace("\r\n", "\n");

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-8")]
    public void P36_is_registered_and_documented()   // [AC-cn-player-collection-8]
    {
        var e = IpcContract.Entries.Single(x => x.Label == "Penumbra.GetDrawObjectInfo.V5");
        Assert.Equal("Penumbra", e.Owner);
        Assert.Equal(IpcKind.Func, e.Kind);
        Assert.Equal([typeof(nint)], e.Arguments);
        Assert.Equal(typeof(ValueTuple<nint, ValueTuple<Guid, string>>), e.Returns);

        var doc = Doc();
        Assert.Contains("| P36 Penumbra | `Penumbra.GetDrawObjectInfo.V5` | Func | `nint` drawObject", doc);
        Assert.Contains("| P36 | Penumbra.Api.dll | Penumbra.Api.IpcSubscribers.GetDrawObjectInfo |", doc);
        Assert.Contains("| P36 return tuple |", doc);
        var p33 = doc.Split('\n').Single(l => l.StartsWith("| P33 Penumbra |", StringComparison.Ordinal));
        Assert.Contains("Raised on the framework thread", p33);
        Assert.Contains("P36 is called only on the framework thread", doc);
    }
}
