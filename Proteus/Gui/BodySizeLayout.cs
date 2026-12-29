namespace Proteus.Gui;

/// <summary>
/// How the Studio's Body size tool is laid out: every size of the bodies ticked comes first and open, one size picked by
/// hand below it. Pure, so it can be tested without ImGui.
/// </summary>
internal static class BodySizeLayout
{
    /// <summary>Whether the section for one size by hand starts open: only where nothing is above it — the game's own gear
    /// has no mod to add every size to.</summary>
    internal static bool ManualDefaultOpen(bool hasSizeSet) => !hasSizeSet;

    /// <summary>Whether it is held open: a refit being made or shown is on the character, and closed it could neither be
    /// saved nor taken off.</summary>
    internal static bool ManualHeldOpen(bool previewUp, bool planning) => previewUp || planning;

    /// <summary>Its ImGui id: one for a mod's gear and one for the game's own, so opening or closing it for one never
    /// decides the other.</summary>
    internal static string ManualId(bool hasSizeSet) => hasSizeSet ? "###retargetManual" : "###retargetManualGame";

    /// <summary>Whether a section was opened this frame: it was closed, or not drawn at all, the frame before — another tool
    /// or tab was up, where a body may have been installed since.</summary>
    internal static bool JustOpened(bool open, bool wasOpen, int lastDrawn, int frame)
        => open && (!wasOpen || frame - lastDrawn > 1);
}
