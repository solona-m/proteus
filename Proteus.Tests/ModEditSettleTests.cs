using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>Penumbra's "mod edited" arrives before its save lands, so the Studio's cleanup waits for quiet.</summary>
public class ModEditSettleTests
{
    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-30")]
    public void TakeDue_waits_2s_after_the_last_note_and_matches_the_open_folder_case_insensitively()
    {
        var settle = new ModEditSettle();
        settle.Note("Frock", 1000);

        Assert.False(settle.TakeDue("frock", 2999));
        Assert.True(settle.TakeDue("FROCK", 3000));
        Assert.False(settle.TakeDue("Frock", 9000));   // consumed
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-30")]
    public void Note_rearms_and_other_folders_do_not_trigger()
    {
        var settle = new ModEditSettle();
        settle.Note("Frock", 1000);
        settle.Note("Frock", 2500);                    // another edit: the wait starts again
        Assert.False(settle.TakeDue("Frock", 3000));
        Assert.True(settle.TakeDue("Frock", 4500));

        settle.Note("Other", 5000);
        Assert.False(settle.TakeDue("Frock", 8000));   // settled, but not the open mod: dropped
        Assert.False(settle.TakeDue("Other", 9000));   // and not kept for later
        Assert.False(settle.TakeDue(null, 9000));
    }
}
