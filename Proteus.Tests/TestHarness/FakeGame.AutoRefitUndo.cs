using System;
using System.Collections.Generic;
using System.IO;

namespace Proteus.Tests.TestHarness;

/// <summary>The fake game's side of the worn-refit undo (<c>AutoRefitUndoJob</c>, #122).</summary>
internal sealed partial class FakeGame
{
    /// <summary>Mods the fake reads as made by Proteus (game gear).</summary>
    public HashSet<string> ProteusMade { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the undo may start.</summary>
    public bool UndoCanStart { get; set; } = true;

    /// <summary>The mod roots the undo was run for.</summary>
    public List<string> UndoAsked { get; } = [];

    /// <summary>The slot each undo was asked for; null for the whole mod.</summary>
    public List<string?> UndoSlots { get; } = [];

    public bool IsMadeByProteus(string modRoot) => ProteusMade.Contains(Path.GetFileName(modRoot));

    /// <summary>By default takes the one auto refit entry out of the record, as auto refit's Undo does.</summary>
    public bool RunAutoRefitUndoFor(string modRoot, string? slot)
    {
        lock (UndoAsked) UndoAsked.Add(Path.GetFileName(modRoot));
        lock (UndoSlots) UndoSlots.Add(slot);
        if (!UndoCanStart) return false;
        string record = Path.Combine(modRoot, "Proteus", "bodyretarget.json");
        if (File.Exists(record))
        {
            File.WriteAllText(record, "{\"Group\":\"\",\"Options\":[]}");
            // As a real undo does: the group switched back (gone from SwitchedOn) and the piece declined.
            string dir = Path.GetFileName(modRoot);
            PreferenceJson = $"{{\"BodyDir\":\"Rue\",\"SwitchedOn\":[],\"Declined\":[\"{RefitTopPath}|{dir.ToLowerInvariant()}\"]}}";
        }
        return true;
    }
}
