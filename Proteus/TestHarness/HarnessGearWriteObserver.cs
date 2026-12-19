using System;
using System.Collections.Generic;
using Proteus.Services;

namespace Proteus.TestHarness;

/// <summary>
/// Records gear-binding writes into the harness's binding session while the harness has any change recorded (D23): the
/// mod's Before is read and the session record written before the write, and the write is noted for put-back after it.
/// With nothing recorded it does nothing, so a gear write never starts a session. Framework thread.
/// </summary>
internal sealed class HarnessGearWriteObserver(HarnessChanges changes) : IGearWriteObserver
{
    private readonly Dictionary<string, PermanentSetting> before = new(StringComparer.OrdinalIgnoreCase);

    public bool Recording => !changes.Empty;

    public string? Before(Guid collection, string mod)
    {
        if (changes.Bindings.BeginExternalPermanent(collection, mod, out var was) is { } refused) return refused.Code;
        before[mod] = was;
        return null;
    }

    public void After(Guid collection, string mod)
    {
        if (!before.Remove(mod, out var was)) return;
        changes.Bindings.NoteExternalPermanent(collection, mod, was);
        changes.Bindings.MarkGearWritten(mod);
    }
}
