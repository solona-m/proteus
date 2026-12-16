using System;
using System.Collections.Generic;
using Penumbra.Api.Enums;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

public class PriorityWriteCheckTests
{
    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Verify_notes_stuck_already_and_unverified()
    {
        Assert.True(PriorityWriteCheck.Accepted(PenumbraApiEc.Success, out var a1));
        Assert.False(a1);
        Assert.True(PriorityWriteCheck.Accepted(PenumbraApiEc.NothingChanged, out var a2));
        Assert.True(a2);
        Assert.False(PriorityWriteCheck.Accepted(PenumbraApiEc.ModMissing, out _));

        PriorityWrite[] writes = [new("a", 5, false), new("b", 3, true), new("c", 2, false), new("d", 1, false)];
        var live = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 5, ["b"] = 3, ["c"] = 9 };

        var (notes, stuck) = PriorityWriteCheck.Verify(live, writes);
        Assert.Equal(["a=5", "b=3 (already)"], notes);
        Assert.Equal(["c=9, wanted 2", "d=(no settings), wanted 1"], stuck);

        var (unverified, none) = PriorityWriteCheck.Verify(null, writes);
        Assert.All(unverified, n => Assert.EndsWith("(unverified)", n));
        Assert.Empty(none);
    }
}
