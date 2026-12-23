using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>Where issue sweep E's fixes are wired in, in classes a test can't build (the Studio's panels, the compositor). Textual.</summary>
public class IssueSweepEWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");
    private static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative)).Replace("\r\n", "\n");

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-2")]
    public void Panel_SaysTheManifestIsInUse_AndReadsAgain()
    {
        string panel = Source("Gui/SizeSetPanel.cs");
        string read = SourceText.Method(panel, "private void ReadPieces(");
        Assert.Contains("done.Exception?.InnerException as PenumbraModMeta.ManifestInUseException", read);
        Assert.Contains("piecesHeld != null && Environment.TickCount64 - piecesHeldAt > ScanRetryMs", read);
        Assert.Contains("if (piecesHeld != null) ImGui.TextWrapped(piecesHeld);", SourceText.Method(panel, "public void Draw("));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-20")]
    public void Panel_ShowsWhyTheModWasNotReloaded_OnEveryEnd()
    {
        string panel = Source("Gui/SizeSetPanel.cs");
        Assert.Contains("why => notReloaded = why", SourceText.Method(panel, "private void Start("));
        // Set before the cancelled and failed branches return.
        string consume = SourceText.Method(panel, "private void Consume(");
        int set = consume.IndexOf("warnings = notReloaded is { } why ? [why] : [];", System.StringComparison.Ordinal);
        Assert.True(set >= 0 && set < consume.IndexOf("task.IsCanceled", System.StringComparison.Ordinal));
    }
}
