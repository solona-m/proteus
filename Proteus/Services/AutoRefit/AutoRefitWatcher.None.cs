using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Proteus.Interop;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>A part set to None (<see cref="AutoRefitPreference.NotRefitted"/>): its worn piece keeps the file it draws, also
/// when another piece's refit switches an option both are in. <see cref="NoneGuard"/> decides; this gathers and says.</summary>
public sealed partial class AutoRefitWatcher
{
    /// <summary>The worn None pieces and the mod's ticked options, read together on the framework thread.</summary>
    private sealed record NoneLook(IReadOnlyDictionary<string, List<string>>? Options, IReadOnlyList<NoneGuard.Piece> Pieces)
    {
        /// <param name="redirects">What the mod publishes; null when it could not be read.</param>
        public NoneGuard Against(IReadOnlyList<PenumbraModMeta.Redirect>? redirects)
            => NoneGuard.Over(redirects, Options, Pieces);
    }

    /// <summary>The parts set to None beside the piece being refitted. Framework thread.</summary>
    private List<string> NoneSlots(Request r)
        => PreferenceOf(r.Collection) is { } pref
            ? AutoRefitDecisions.Slots.Where(s => s != r.Slot && pref.IsNone(s)).ToList()
            : [];

    /// <summary>What the worn None pieces draw now. Null when no part is None, or nothing is worn in one. Framework
    /// thread.</summary>
    /// <param name="dir">The mod about to be switched.</param>
    /// <param name="effective">Every mod's settings as drawn, when read already.</param>
    private NoneLook? LookAtNone(Request r, string dir,
                                 IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? effective = null)
    {
        var none = NoneSlots(r);   // first, so nothing is read for everyone else
        if (none.Count == 0) return null;

        var models = penumbra.GetActivePlayerModelPaths();
        // Mid-redraw nothing is drawn for a moment: what the walk saw stands in.
        var worn = DrawnModelPaths.HasBodySlotModel(models)
            ? DrawnModelPaths.EquippedPartModelsFromModels(models).ToDictionary(m => "_" + m.Key, m => m.Value, StringComparer.Ordinal)
            : r.BodyPaths;
        string? modsRoot = penumbra.GetModDirectory();
        var pieces = new List<NoneGuard.Piece>();
        foreach (string slot in none)
        {
            if (worn == null || !worn.TryGetValue(slot, out string? gamePath)) continue;
            var (piece, resolved, _, _) = Resolve(gamePath, modsRoot);
            bool ours = string.Equals(piece.ModDir, SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase);
            pieces.Add(new NoneGuard.Piece(slot, gamePath,
                                           string.Equals(piece.ModDir, dir, StringComparison.OrdinalIgnoreCase) ? piece.Rel : null,
                                           Unsure: modsRoot == null || resolved == null || ours
                                                   || AutoRefitDecisions.DrawnFromPreview(resolved, LiveBrushPreview.IsPreviewFile)));
        }
        if (pieces.Count == 0) return null;
        effective ??= penumbra.GetCollectionModSettings(r.Collection, ignoreTemporary: false);
        return new NoneLook(TickedIn(effective, dir), pieces);
    }

    /// <summary>What a mod has ticked; null only when Penumbra gave no answer. A mod the collection has no settings for,
    /// as one just made for the game's own gear, has nothing ticked.</summary>
    internal static IReadOnlyDictionary<string, List<string>>? TickedIn(
        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? effective, string dir)
        => effective == null ? null : OptionsOf(effective, dir) ?? new Dictionary<string, List<string>>();

    /// <summary>The guard over a mod as it stands, or null when there is no None piece to keep. On a worker: reading the
    /// mod may wait for it.</summary>
    private async Task<NoneGuard?> NoneGuardFor(Request r, string root)
    {
        if (await OnFramework(() => LookAtNone(r, Path.GetFileName(root))) is not { } look) return null;
        return look.Against(PenumbraModMeta.TryReadAllRedirects(root));
    }

    /// <summary>The None slots a switch of <paramref name="group"/> would change; none without a guard.</summary>
    /// <param name="choose">The selection to make of what the group has ticked.</param>
    private static IReadOnlyList<string> WouldChange(NoneGuard? guard, string group,
                                                     Func<IReadOnlyCollection<string>?, List<string>> choose,
                                                     (string Option, string? CutFrom)? saving = null)
        => guard == null ? [] : guard.Changed(group, choose(guard.Ticked(group)), saving);

    /// <summary>The None slots a remake's switch-back would change, over every group it switches.</summary>
    private static IReadOnlyList<string> SwitchBackWouldChange(NoneGuard? guard, string root, AutoRefitDecisions.Remake remake,
                                                               (string Group, string Option, string? WornOption)? authorSize)
        => guard == null ? []
            : AutoRefitDecisions.SwitchBacks(remake, authorSize).Where(sb => sb.Options.Count > 0)
                  .SelectMany(sb => WouldChange(guard, sb.Group, ticked => RefitCore.SwitchBackSelection(
                                        RefitCore.IsMulti(root, sb.Group), ticked, sb.Options, sb.CutFrom)))
                  .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>A piece left as it is because its refit would change one set to None: said under the setting, with the way
    /// out. Nothing is said when <paramref name="kept"/> is empty.</summary>
    /// <returns>Whether it was left.</returns>
    private bool LeftForNone(Request r, string dir, string group, string option, NoneGuard guard, IReadOnlyList<string> kept)
    {
        if (kept.Count == 0) return false;
        string item = string.Format(Strings.AutoRefit.ItemInModFmt, r.Worn.ModDir ?? dir, SlotName(r.Slot));
        log.Information("[Proteus] auto refit: {0} left as it is: {1} / {2} would change {3}, set to None{4}", item, group, option,
                        string.Join(", ", kept), guard.Unreadable ? " (the mod could not be read)" : "");
        Outcome(r, onTarget: false, null);
        Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.HeldByNone.Fmt",
                "[Proteus] {0} was left as it is: refitting it would change your {1}, which is set to None. Undo its refit, then "
              + "use \"Refit what I'm wearing now\" to size it on its own."),
                item, string.Join(", ", kept.Select(SlotName))), problem: true);
        return true;
    }
}
