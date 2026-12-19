using System;
using System.Threading.Tasks;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>The Studio's keyed skin claims (<see cref="KeptOnOwnClaimCache"/>): one task a key, read only once done.</summary>
public class KeptOnOwnClaimCacheTests
{
    private static readonly KeptOnOwnClaimCache.ClaimKey A = new("garment", "chest/medium.mdl", "legs/large.mdl");
    private static readonly KeptOnOwnClaimCache.ClaimKey B = new("garment", "chest/yiggle.mdl", "legs/large.mdl");
    private static readonly KeptOnOwnSkin.ClaimAnswer Lifted = new(false, null);

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    public void A_key_with_no_answer_and_no_task_is_needed_once()
    {
        var cache = new KeptOnOwnClaimCache();
        Assert.Equal([A], cache.Need([A]));
        var task = new TaskCompletionSource<KeptOnOwnSkin.ClaimAnswer>();
        cache.Start(A, task.Task);
        Assert.Empty(cache.Need([A]));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    public void A_pending_claim_is_busy_and_has_no_answer()
    {
        var cache = new KeptOnOwnClaimCache();
        var task = new TaskCompletionSource<KeptOnOwnSkin.ClaimAnswer>();
        cache.Need([A]);
        cache.Start(A, task.Task);
        Assert.True(cache.AnyPending);
        Assert.Null(cache.Answer(A));
        task.SetResult(Lifted);
        Assert.Equal(Lifted, cache.Answer(A));
        Assert.False(cache.AnyPending);
        Assert.Empty(cache.Need([A]));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    public void AnyPending_stays_true_until_every_started_task_for_a_still_wanted_key_completes()
    {
        var cache = new KeptOnOwnClaimCache();
        var a = new TaskCompletionSource<KeptOnOwnSkin.ClaimAnswer>();
        var b = new TaskCompletionSource<KeptOnOwnSkin.ClaimAnswer>();
        cache.Need([A, B]);
        cache.Start(A, a.Task);
        cache.Start(B, b.Task);
        a.SetResult(Lifted);
        Assert.True(cache.AnyPending);
        b.SetResult(Lifted);
        Assert.False(cache.AnyPending);
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-14")]
    public void A_pruned_pending_key_stops_counting_and_its_late_result_is_dropped()
    {
        var cache = new KeptOnOwnClaimCache();
        var a = new TaskCompletionSource<KeptOnOwnSkin.ClaimAnswer>();
        cache.Need([A]);
        cache.Start(A, a.Task);
        Assert.Equal([B], cache.Need([B]));
        Assert.False(cache.AnyPending);
        a.SetResult(Lifted);
        Assert.Null(cache.Answer(A));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-14")]
    public void Wanting_nothing_prunes_every_answer()
    {
        var cache = new KeptOnOwnClaimCache();
        cache.Need([A]);
        cache.Start(A, Task.FromResult(Lifted));
        Assert.Equal(Lifted, cache.Answer(A));
        Assert.Empty(cache.Need([]));
        Assert.Null(cache.Answer(A));
        Assert.Equal([A], cache.Need([A]));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void A_failed_task_is_an_error_answer_which_holds()
    {
        var cache = new KeptOnOwnClaimCache();
        cache.Need([A]);
        cache.Start(A, Task.FromException<KeptOnOwnSkin.ClaimAnswer>(new InvalidOperationException("boom")));
        var answer = cache.Answer(A);
        Assert.NotNull(answer);
        Assert.Contains("boom", answer!.Value.Error);
    }
}
