using System.IO;
using Proteus.Gui;

namespace Proteus.Services;

/// <summary>
/// One other size's bytes from before the brush, and its file as it stood when they were read or last written from. A file
/// that is no longer that one was made again or changed since, and must not be written from these bytes (#182).
/// </summary>
internal sealed class BrushSizeBase
{
    private LiveBrush.PickStamp? stamp;

    public byte[] Bytes { get; }

    private BrushSizeBase(byte[] bytes, LiveBrush.PickStamp? stamp) => (Bytes, this.stamp) = (bytes, stamp);

    /// <summary>Read a size's file. Stamped before the read, so a change during it counts as one.</summary>
    public static BrushSizeBase Read(string file)
    {
        var before = LiveBrush.PickStamp.Of(file);
        return new BrushSizeBase(File.ReadAllBytes(file), before);
    }

    /// <summary>The brush wrote the file from these bytes.</summary>
    public void NoteWritten(string file) => stamp = LiveBrush.PickStamp.Of(file);

    /// <summary>Whether something other than the brush changed the file since; so too when it is gone.</summary>
    public bool Replaced(string file) => stamp is not { } was || LiveBrush.PickStamp.Of(file) != was;
}
