using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="RefitModService.PendingQueue"/>: the mods waiting to be switched on, now that the Studio registers
/// accessories through the same service as refits — first in, first out, each with its whole window from when it
/// reaches the head.
/// </summary>
public class RefitModServiceQueueTests
{
    private static RefitModService.Pending Entry(string dir) => new(dir, dir, 0, null);

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-28")]
    public void Deadline_starts_at_head()
    {
        var q = new RefitModService.PendingQueue();
        q.Enqueue(Entry("Refit"));
        q.Enqueue(Entry("Accessory"));

        var head = q.Head(now: 1_000, timeoutMs: 10_000, out bool reached)!.Value;
        Assert.True(reached);
        Assert.Equal("Refit", head.DirName);
        Assert.Equal(11_000, head.Deadline);

        // Asked again: the deadline is not restamped.
        Assert.Equal(11_000, q.Head(7_000, 10_000, out reached)!.Value.Deadline);
        Assert.False(reached);

        // The head held its slot for 60% of its window; the next one still gets all of its own.
        q.Dequeue();
        var next = q.Head(now: 7_000, timeoutMs: 10_000, out reached)!.Value;
        Assert.True(reached);
        Assert.Equal("Accessory", next.DirName);
        Assert.Equal(17_000, next.Deadline);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-28")]
    public void Ensure_while_accessory_pending_both_filed_and_enabled_in_order()
    {
        var q = new RefitModService.PendingQueue();
        q.Enqueue(Entry("Accessory (Robe)"));
        q.Enqueue(Entry("Robe — Body"));
        Assert.Equal(2, q.Count);
        Assert.Equal("Accessory (Robe)", q.Head(0, 1, out _)!.Value.DirName);
        q.Dequeue();
        Assert.Equal("Robe — Body", q.Head(0, 1, out _)!.Value.DirName);
        q.Dequeue();
        Assert.Null(q.Head(0, 1, out _));
        q.Dequeue();   // empty: harmless
        Assert.Equal(0, q.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-28")]
    public void IsPendingFor_tracks_one_mod()
    {
        var q = new RefitModService.PendingQueue();
        q.Enqueue(Entry("Copy"));
        q.Enqueue(Entry("Accessory"));
        Assert.True(q.Contains("copy"));
        Assert.True(q.Contains("Accessory"));
        Assert.False(q.Contains("Other"));
        q.Dequeue();
        Assert.False(q.Contains("Copy"));
        Assert.True(q.Contains("Accessory"));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-25")]
    public void A_left_off_entry_keeps_its_flag_through_the_queue()
    {
        var q = new RefitModService.PendingQueue();
        q.Enqueue(new RefitModService.Pending("Harness", "Harness", 0, "Proteus/Harness", Enable: false));
        var head = q.Head(0, 5, out _)!.Value;
        q.ReplaceHead(head with { ListPath = null });
        Assert.False(q.Head(0, 5, out _)!.Value.Enable);
        Assert.True(Entry("Other").Enable);   // the default: switched on
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    public void ReplaceHead_keeps_the_rest_in_order()
    {
        var q = new RefitModService.PendingQueue();
        q.Enqueue(new RefitModService.Pending("A", "A", 0, "Proteus/A"));
        q.Enqueue(Entry("B"));
        var head = q.Head(0, 5, out _)!.Value;
        q.ReplaceHead(head with { ListPath = null });
        Assert.Null(q.Head(0, 5, out _)!.Value.ListPath);
        Assert.Equal(5, q.Head(0, 5, out _)!.Value.Deadline);
        q.Dequeue();
        Assert.Equal("B", q.Head(0, 5, out _)!.Value.DirName);
    }
}
