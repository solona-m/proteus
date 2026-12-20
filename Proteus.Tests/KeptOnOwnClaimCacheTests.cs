using System;
using System.Threading.Tasks;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>The Studio's keyed skin claims (<see cref="KeptOnOwnClaimCache"/>): one task a key, read only once done.</summary>
public class KeptOnOwnClaimCacheTests
{
    private static readonly byte[] Bytes = [1, 2, 3];
    private static readonly KeptOnOwnClaimCache.ClaimKey A = new("garment", Bytes, "YAB+", "chest/medium.mdl", "legs/large.mdl");
    private static readonly KeptOnOwnClaimCache.ClaimKey B = new("garment", Bytes, "YAB+", "chest/yiggle.mdl", "legs/large.mdl");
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
        Assert.False(answer.Value.Claims);
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-14")]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void The_same_garment_reloaded_after_an_edit_is_checked_again()
    {
        // Same mod, model and made-for files; the Studio reloaded the model after an edit, as a new array of the same bytes.
        var cache = new KeptOnOwnClaimCache();
        cache.Need([A]);
        cache.Start(A, Task.FromResult(Lifted));
        var edited = A with { Garment = [1, 2, 3] };
        Assert.NotEqual(A, edited);
        Assert.Null(cache.Answer(edited));
        Assert.Equal([edited], cache.Need([edited]));
        Assert.Null(cache.Answer(A));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void Another_body_mods_files_of_the_same_name_are_checked_again()
    {
        var cache = new KeptOnOwnClaimCache();
        cache.Need([A]);
        cache.Start(A, Task.FromResult(Lifted));
        var other = A with { BodyDir = "Bibo+" };
        Assert.Null(cache.Answer(other));
        Assert.Equal([other], cache.Need([other]));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void A_cancelled_task_is_an_error_answer_which_holds()
    {
        var cache = new KeptOnOwnClaimCache();
        cache.Need([A]);
        cache.Start(A, Task.FromCanceled<KeptOnOwnSkin.ClaimAnswer>(new System.Threading.CancellationToken(true)));
        var answer = cache.Answer(A);
        Assert.NotNull(answer);
        Assert.NotNull(answer!.Value.Error);
        Assert.False(answer.Value.Claims);
        Assert.False(cache.AnyPending);
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void A_failure_is_said_once_a_key()
    {
        var cache = new KeptOnOwnClaimCache();
        cache.Need([A, B]);
        cache.Start(A, Task.FromResult(new KeptOnOwnSkin.ClaimAnswer(false, "unreadable")));
        cache.Start(B, Task.FromResult(Lifted));
        Assert.Equal([(A, "unreadable")], cache.NewFailures());
        Assert.Empty(cache.NewFailures());
        // Asked again after it was dropped, a fresh failure is said again.
        cache.Need([]);
        cache.Need([A]);
        cache.Start(A, Task.FromResult(new KeptOnOwnSkin.ClaimAnswer(false, "unreadable")));
        Assert.Single(cache.NewFailures());
    }
}
