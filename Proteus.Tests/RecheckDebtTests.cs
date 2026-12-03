using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#154: the materials reload a pending moved-base re-check owes, merged, judged and closed.</summary>
public class RecheckDebtTests
{
    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-29")]
    public void A_closed_holder_refuses_a_merge()
    {
        var h = new RecheckDebt();
        Assert.True(h.TryMerge(5, false, true));
        Assert.Equal(new RecheckDebt.Debt(5, false, true), h.Close());
        Assert.False(h.TryMerge(9, true, false));
        Assert.Null(h.Take());
        Assert.Null(h.Close());
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-21")]
    public void Merges_combine_and_Take_clears()
    {
        var h = new RecheckDebt();
        Assert.True(h.TryMerge(10, false, true));
        Assert.True(h.TryMerge(7, true, true));
        Assert.True(h.TryMerge(12, false, false));
        Assert.Equal(new RecheckDebt.Debt(12, true, false), h.Take());
        Assert.Null(h.Take());
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-21")]
    public void A_debt_merged_after_the_verdict_is_left_for_Close()
    {
        var h = new RecheckDebt();
        h.TryMerge(1, false, true);
        Assert.NotNull(h.Take());
        Assert.True(h.TryMerge(3, true, true));
        Assert.Equal(new RecheckDebt.Debt(3, true, true), h.Close());
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-29")]
    public void Concurrent_merge_and_close_lose_nothing()
    {
        for (int round = 0; round < 20; round++)
        {
            var h = new RecheckDebt();
            var merged = new ConcurrentBag<long>();
            int closedAfter = 0;
            RecheckDebt.Debt? atClose = null;
            using var go = new ManualResetEventSlim(false);
            var mergers = Enumerable.Range(1, 1000).Select(i => Task.Run(() =>
            {
                go.Wait();
                if (h.TryMerge(i, i % 2 == 0, true)) merged.Add(i);
                else Interlocked.Increment(ref closedAfter);
            })).ToArray();
            var closer = Task.Run(() => { go.Wait(); atClose = h.Close(); });
            go.Set();
            Task.WaitAll([.. mergers, closer]);

            Assert.Equal(1000, merged.Count + closedAfter);
            Assert.False(h.TryMerge(0, false, true));   // closed for good
            if (merged.IsEmpty)
                Assert.Null(atClose);
            else
            {
                // Every merge that got in is in what Close returned: the newest tick, held if any even one was.
                Assert.NotNull(atClose);
                Assert.Equal(merged.Max(), atClose!.Value.Tick);
                Assert.Equal(merged.Any(i => i % 2 == 0), atClose.Value.OwedWhileHeld);
            }
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-29")]
    public void Two_holders_with_equal_contents_are_not_equal()
    {
        var a = new RecheckDebt();
        var b = new RecheckDebt();
        a.TryMerge(4, true, false);
        b.TryMerge(4, true, false);
        Assert.False(a.Equals(b));
        Assert.False(ReferenceEquals(a, b));
        Assert.False(typeof(RecheckDebt).IsValueType);

        var pending = new ConcurrentDictionary<string, RecheckDebt>();
        pending["m"] = a;
        Assert.False(pending.TryRemove(new KeyValuePair<string, RecheckDebt>("m", b)));
        Assert.Same(a, pending["m"]);
        Assert.True(pending.TryRemove(new KeyValuePair<string, RecheckDebt>("m", a)));
    }
}
