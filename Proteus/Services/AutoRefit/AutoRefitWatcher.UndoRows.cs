using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Proteus.Services;

/// <summary>What Settings lists under "Resized automatically": each worn piece with an undo of its own.</summary>
public sealed partial class AutoRefitWatcher
{
    /// <summary>A worn piece the automatic refit sized, as Settings shows it.</summary>
    /// <param name="ModName">The mod's name in Penumbra.</param>
    /// <param name="Row">The piece, its size, and what goes back with it (see <see cref="AutoRefitUndo.Row"/>).</param>
    internal sealed record WornUndo(string ModName, AutoRefitUndo.Row Row);

    /// <summary>How often the list is looked at again while it is on screen.</summary>
    private const long UndoRowsMs = 2000;

    private IReadOnlyList<WornUndo> undoRows = [];
    private long undoRowsAt;
    private string undoRowsKey = "";
    private int readingUndoRows;

    /// <summary>
    /// The worn pieces with something to undo, for the settings while they are on screen. What is worn and ticked is asked
    /// for every <see cref="UndoRowsMs"/>; the mods' records are read only once that changed, and on a worker. Framework
    /// thread.
    /// </summary>
    internal IReadOnlyList<WornUndo> WornUndoRows()
    {
        long now = Environment.TickCount64;
        if (disposed || Undoing || current.Busy || (undoRowsAt != 0 && now - undoRowsAt < UndoRowsMs)) return undoRows;
        undoRowsAt = now;
        if (penumbra.GetModDirectory() is not { Length: > 0 } modsRoot || penumbra.GetPlayerCollection() is not { } collection
            || PreferenceOf(collection.Id) is not { } live)
        {
            (undoRows, undoRowsKey) = ([], "");
            return undoRows;
        }

        var worn = ReadWorn(penumbra.GetActivePlayerModelPaths(), modsRoot, out _)
                   .Where(kv => kv.Value.ModDir != null)
                   .Select(kv => (Slot: kv.Key, ModDir: kv.Value.ModDir!, kv.Value.GamePath, kv.Value.Rel))
                   .OrderBy(w => Array.IndexOf(AutoRefitDecisions.WornSlots, w.Slot)).ToList();
        var ticked = worn.Select(w => w.ModDir).Distinct(StringComparer.OrdinalIgnoreCase)
                         .ToDictionary(d => d, d => penumbra.GetModSettings(collection.Id, d)?.Options, StringComparer.OrdinalIgnoreCase);
        // The options' own places in the preference as well: an undo of a size made by hand changes nothing else here.
        string key = collection.Id + "\n" + string.Join("\n", worn.Select(w => $"{w.Slot}|{w.ModDir}|{w.GamePath}|{w.Rel}"))
                     + "\n" + string.Join("\n", ticked.SelectMany(t => (t.Value ?? []).Select(o => $"{t.Key}|{o.Key}|{string.Join("\u001f", o.Value)}")))
                     + "\n" + string.Join("\n", live.SwitchedOn.Concat(live.AuthorSwitchedOn.Select(a => a.Key + "=" + a.Value)));
        if (key == undoRowsKey || Interlocked.Exchange(ref readingUndoRows, 1) != 0) return undoRows;
        undoRowsKey = key;

        var pref = live.Copy();
        var names = penumbra.GetAllModsQuiet();
        _ = Task.Run(() =>
        {
            try
            {
                undoRows = AutoRefitUndo.Rows(modsRoot, worn.Select(w => (w.Slot, w.ModDir, w.GamePath)).ToList(), pref,
                                              (dir, group) => ticked.GetValueOrDefault(dir)?
                                                  .FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value)
                    .Select(r => new WornUndo(names != null && names.TryGetValue(r.ModDir, out string? n) && n.Length > 0 ? n : r.ModDir, r))
                    .ToList();
            }
            catch (Exception e)
            {
                // A mod being written, or gone since: nothing listed, and read again at the next change.
                log.Debug("[Proteus] auto refit: the worn pieces' undo list could not be read: {0}", e.Message);
                (undoRows, undoRowsKey) = ([], "");
            }
            finally
            {
                Volatile.Write(ref readingUndoRows, 0);
            }
        });
        return undoRows;
    }

    /// <summary>Undo the automatic refit of the one piece listed. Should it have come off since, or another model of the mod
    /// be in its slot, nothing is undone, and that is said. Framework thread.</summary>
    internal void UndoWornPiece(AutoRefitUndo.Row row)
    {
        var worn = ReadWorn(penumbra.GetActivePlayerModelPaths(), penumbra.GetModDirectory(), out _);
        if (worn.TryGetValue(row.Slot, out var now) && AutoRefitUndo.SamePiece(now.GamePath, row.GamePath)) UndoWorn(row.ModDir, row.Slot);
        else current = new View(Localization.Strings.AutoRefit.UndoNothing);
    }
}
