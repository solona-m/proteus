using System;
using System.Reflection;
using System.Threading;
using Dalamud.Plugin.Services;

namespace Proteus.Refit.Glb;

/// <summary>
/// The game data the exporter's <see cref="Proteus.Services.TextureLoader"/> is given: every member records the call and
/// throws. The loader swallows exceptions, so the throw alone would pass for a missing file; the record is what
/// <see cref="GlbCommand"/> checks, exiting 1 without writing if anything asked for a game file.
/// </summary>
public class ThrowingDataManager : DispatchProxy
{
    private int calls;

    /// <summary>How many times anything was asked of the game data.</summary>
    public int Calls => Volatile.Read(ref calls);

    internal static (IDataManager Data, ThrowingDataManager Recorder) Create()
    {
        var data = Create<IDataManager, ThrowingDataManager>();
        return (data, (ThrowingDataManager)(object)data);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        Interlocked.Increment(ref calls);
        throw new InvalidOperationException("The glb exporter never reads game data.");
    }
}
