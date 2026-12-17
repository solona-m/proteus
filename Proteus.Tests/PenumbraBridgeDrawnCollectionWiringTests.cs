using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The drawn-collection watch's wiring inside <c>PenumbraBridge</c> and <c>Plugin</c>, which a test cannot build (Dalamud
/// IPC and game memory), pinned by reading the source like <see cref="IdleDiskIoWiringTests"/>. Change these with the code.
/// </summary>
public class PenumbraBridgeDrawnCollectionWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    private static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative));

    private static string Bridge => Source(Path.Combine("Interop", "PenumbraBridge.cs"));

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, System.StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-1")]
    public void GetPlayerCollection_resolves_through_the_watch()   // [AC-cn-player-collection-1]
    {
        var body = Method(Bridge, "public (Guid Id, string Name)? GetPlayerCollection()");
        Assert.Contains("PlayerCollectionResolver.Resolve(result, drawnWatch?.Published)", body);
        Assert.DoesNotContain("if (!result.ObjectValid) return null;", body);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-9")]
    public void GetPlayerCollection_keeps_its_error_log()   // [EDGE-cn-player-collection-9]
        => Assert.Contains("log.Error(ex, \"GetCollectionForObject failed\")",
                           Method(Bridge, "public (Guid Id, string Name)? GetPlayerCollection()"));

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-5")]
    public void Framework_update_raises_PlayerCollectionChanged_through_the_detector()   // [AC-cn-player-collection-5]
    {
        var update = Method(Bridge, "private void OnFrameworkUpdate(");
        Assert.Contains("drawnWatch.Tick(", update);
        Assert.Contains("NoteCollection(fromWatch: true)", update);
        var note = Method(Bridge, "private void NoteCollection(");
        Assert.Contains("collectionChanges.Note(GetPlayerCollectionId(), fromWatch)", note);
        Assert.Contains("PlayerCollectionChanged?.Invoke()", note);
        Assert.Contains("NoteCollection(fromWatch: false)", Method(Bridge, "private void OnGameObjectRedrawn("));
        Assert.Contains("framework.Update += OnFrameworkUpdate", Method(Bridge, "public PenumbraBridge("));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-7")]
    public void Unavailable_resets_the_watch()   // [EDGE-cn-player-collection-7]
    {
        var body = Method(Bridge, "private void OnFrameworkUpdate(");
        var unavailable = Method(body, "if (!IsAvailable)");
        Assert.Contains("drawnWatch.Reset();", unavailable);
        // Only a player the watch answered for is forgotten, so its re-publish after Penumbra returns raises once.
        Assert.Contains("if (drawnWatch.Published != null) collectionChanges.Forget();", unavailable);
    }

    [Fact]
    [Trait("Plan", "AC-cn-player-collection-5")]
    public void Subscriber_failure_is_not_swallowed_by_the_quiet_catch()   // [AC-cn-player-collection-5]
    {
        var body = Method(Bridge, "private void OnFrameworkUpdate(");
        int quiet = body.IndexOf("log.Debug(", System.StringComparison.Ordinal);
        int note = body.IndexOf("NoteCollection(fromWatch: true)", System.StringComparison.Ordinal);
        Assert.True(quiet > 0 && note > quiet, "NoteCollection must run after (outside) the Debug catch");
        Assert.Contains("log.Error(ex, \"[Proteus] player collection changed: a handler failed\")", body[note..]);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-13")]
    public void Watch_only_with_framework_and_objects()   // [EDGE-cn-player-collection-13]
    {
        var ctor = Method(Bridge, "public PenumbraBridge(");
        Assert.Contains("if (framework != null && objects != null)", ctor);
        Assert.Contains("IFramework? framework = null, IObjectTable? objects = null", Bridge);
        // Plugin passes both.
        Assert.Contains("new PenumbraBridge(pluginInterface, log, framework, ObjectTable)", Source("Plugin.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-14")]
    public void Dispose_unsubscribes_update()   // [EDGE-cn-player-collection-14]
        => Assert.Contains("framework.Update -= OnFrameworkUpdate", Method(Bridge, "public void Dispose()"));

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-22")]
    public void Draw_read_and_probe_check_the_framework_thread()   // [EDGE-cn-player-collection-22]
    {
        Assert.Contains("!framework.IsInFrameworkUpdateThread) return (0, 0, false)", Method(Bridge, "(nint Player, nint DrawObject, bool NameReady) ReadLocalPlayerDraw()"));
        Assert.Contains("() => framework.IsInFrameworkUpdateThread", Method(Bridge, "public PenumbraBridge("));
        var probe = Method(Source(Path.Combine("Interop", "PenumbraBridge.Harness.cs")), "internal DrawnCollectionProbe ProbeDrawnCollection()");
        Assert.Contains("!framework.IsInFrameworkUpdateThread", probe);
        Assert.Contains("DrawnOutcome.OffThread", probe);
    }

    [Fact]
    [Trait("Plan", "EDGE-cn-player-collection-24")]
    public void Name_ready_is_a_byte_test_inside_the_helper()   // [EDGE-cn-player-collection-24]
    {
        Assert.Contains("(nint Player, nint DrawObject, bool NameReady) ReadLocalPlayerDraw()", Bridge);
        var body = Method(Bridge, "(nint Player, nint DrawObject, bool NameReady) ReadLocalPlayerDraw()");
        Assert.Contains("go->Name[0] != 0", body);
        Assert.DoesNotContain("TextValue", body);
        Assert.DoesNotContain("ToString", body);
    }
}
