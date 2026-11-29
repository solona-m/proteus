using Proteus.Interop;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The coverage fade reads the shell's index off the live material (it is content-addressed), so a new index under an
/// unchanged normal arrives as a new path and must rebuild the fade rather than reuse one built against the old index.
/// </summary>
public class ShellCoverageFadeTests
{
    private const string Id1 = @"E:\P\Proteus\textures\ss_2_id_1111111111111111.tex";
    private const string Id2 = @"E:\P\Proteus\textures\ss_2_id_2222222222222222.tex";

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-15")]
    public void Cache_is_reused_only_for_the_same_index_path()
    {
        // [EDGE-shell-content-addressed-15]
        Assert.True(ShellCoverageFade.SameBuild(10, 3, Id1, 10, 3, Id1));
        Assert.True(ShellCoverageFade.SameBuild(10, 3, Id1, 10, 3, Id1.Replace('\\', '/').ToUpperInvariant()));
        Assert.True(ShellCoverageFade.SameBuild(10, 3, null, 10, 3, null));
        Assert.False(ShellCoverageFade.SameBuild(10, 3, Id2, 10, 3, Id1));    // index-only change
        Assert.False(ShellCoverageFade.SameBuild(10, 3, Id1, 10, 3, null));   // an index appeared
        Assert.False(ShellCoverageFade.SameBuild(10, 3, null, 10, 3, Id1));   // ...or went away
        Assert.False(ShellCoverageFade.SameBuild(11, 3, Id1, 10, 3, Id1));
        Assert.False(ShellCoverageFade.SameBuild(10, 4, Id1, 10, 3, Id1));
    }
}
