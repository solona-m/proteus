using System;

namespace Proteus.Services;

/// <summary>
/// When the live brush's preview may be shared with sync pairs, and when locked parts come back on the character so
/// it can be. The character and a pair always see the same redirect, so sharing is only ever the saved model, whole.
/// </summary>
internal static class LivePreviewPolicy
{
    /// <summary>
    /// How long the brush must be left alone, off the garment, before locked parts show again and the whole model is
    /// shared. Longer than the 1.5 s autosave, so the save has landed; short enough that a pair catches up in seconds.
    /// </summary>
    public const long LockRevealIdleMs = 3000;

    /// <summary>
    /// The mod file the character can be shown as is the one on disk: nothing changing, nothing waiting to save, every
    /// part drawn, and the file still the one last saved or opened.
    /// </summary>
    public static bool ShouldShare(bool editing, bool savePending, bool hidesParts, bool savedMatches)
        => !editing && !savePending && !hidesParts && savedMatches;

    /// <summary>Show the locked parts again: they would be hidden, and the brush has been left idle long enough.</summary>
    public static bool ShouldRevealLocked(bool locksWouldHide, bool editing, bool hovering, bool savePending,
                                          bool savedMatches, long msSinceActivity)
        => locksWouldHide && !editing && !hovering && !savePending && savedMatches
        && msSinceActivity >= LockRevealIdleMs;

    /// <summary>Put revealed parts away again: the brush is back on the garment, or an edit has begun.</summary>
    public static bool ShouldHideAgain(bool editing, bool hovering) => editing || hovering;

    /// <summary>
    /// A share that could not be made (no managed mod yet, a failed copy) is tried again only once something it
    /// depended on has changed — never every frame on the same answer.
    /// </summary>
    public static bool OwedShareDue(bool owed, string? parkedOn, string current)
        => owed && !string.Equals(parkedOn, current, StringComparison.Ordinal);

    internal enum DrawnVerdict
    {
        /// <summary>No preview had a part in it: judge what was read.</summary>
        Judge,

        /// <summary>A preview still stands in for the host, or nothing has redrawn it since: say nothing, look again
        /// once a preview ends with a redraw.</summary>
        Keep,

        /// <summary>The preview is gone and the character is being redrawn: look again now.</summary>
        Restart,
    }

    /// <summary>
    /// What a drawn check that did not confirm the shell may conclude, when the Studio's preview was drawn in place of the
    /// shell's host during its window (#186): nothing, since the preview wins the host's path on purpose.
    /// </summary>
    /// <param name="seenInWindow">Some read found a preview on a host.</param>
    /// <param name="upNow">The last read did, and no preview has ended since it.</param>
    /// <param name="endedInWindow">A preview ended since the window opened.</param>
    /// <param name="endAskedRedraw">...and asked for a redraw.</param>
    public static DrawnVerdict AfterWindow(bool seenInWindow, bool upNow, bool endedInWindow, bool endAskedRedraw)
        => !seenInWindow && !endedInWindow ? DrawnVerdict.Judge
         : !upNow && endedInWindow && endAskedRedraw ? DrawnVerdict.Restart
         : DrawnVerdict.Keep;

    internal enum SaveOutcome
    {
        /// <summary>Undone back to nothing on a model never saved: the file was left as it was.</summary>
        NothingWritten,

        /// <summary>The write failed; what is on screen is not on disk.</summary>
        Failed,

        /// <summary>The edit was written.</summary>
        Written,
    }

    /// <summary>
    /// The save record after a save: the one before it when nothing was written (the file is untouched, and so still
    /// what is on screen), none when the write failed, and the file as it now stands when it was written.
    /// </summary>
    public static SavedEdit? RecordAfterSave(SaveOutcome outcome, SavedEdit? previous, Func<SavedEdit?> restat)
        => outcome switch
        {
            SaveOutcome.NothingWritten => previous,
            SaveOutcome.Written        => restat(),
            _                          => null,
        };

    /// <summary>
    /// The open file as Proteus last knew it, after a save: what tells a file replaced by something else. Unlike
    /// <see cref="RecordAfterSave"/> a failed save keeps it, or the retry could not tell a model made again meanwhile and
    /// would write the old one over it (#182) — unless the save failed after writing the model, when the file is our own.
    /// </summary>
    public static SavedEdit? KnownFileAfterSave(SaveOutcome outcome, bool modelWritten, SavedEdit? previous,
                                                Func<SavedEdit?> restat)
        => outcome == SaveOutcome.Written || (outcome == SaveOutcome.Failed && modelWritten) ? restat() : previous;
}

/// <summary>The mod file the edit on screen was last saved to (or opened from), as it stood on disk then.</summary>
internal sealed record SavedEdit(string ModDir, string Rel, string FullPath, long Length, DateTime WriteUtc)
{
    /// <summary>Identifies this exact save, for telling whether it is already shared.</summary>
    public string Stamp => $"{FullPath}|{Length}|{WriteUtc.Ticks}";

    public bool Matches(string? modDir, string? rel, long length, DateTime writeUtc)
        => string.Equals(ModDir, modDir, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Norm(Rel), Norm(rel), StringComparison.OrdinalIgnoreCase)
        && Length == length && WriteUtc == writeUtc;

    private static string? Norm(string? rel) => rel?.Replace('\\', '/');
}
