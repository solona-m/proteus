using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Proteus.Services;

/// <summary>
/// Resolves a concrete Glasses-slot item to use as the invisible facewear host: Glamourer needs a real row id,
/// and the redirect needs its model set. Every row is a real item a player can wear, and while hosted the carrier's
/// model is replaced, so a player's own pair of the same item vanishes: the carrier is an obscure pair,
/// <see cref="PreferredModelSet"/>-<see cref="PreferredVariant"/>, not the lowest row (Oval Spectacles, widely worn).
/// The choice is stable across sessions (needed to detect and clean up our own injection). While the invisible-glasses
/// option is on, a worn carrier item is taken over as Proteus's own — hosted on or taken off — even when Proteus did not
/// equip it (a Glamourer design or automation saved with our pair puts it back); the option's tooltip says so.
/// </summary>
public static class InvisibleGlasses
{
    /// <summary>Gold Eyepatch (Right), e5521 v0003.</summary>
    public const int PreferredModelSet = 5521;

    /// <inheritdoc cref="PreferredModelSet"/>
    public const int PreferredVariant = 3;

    /// <param name="Variant">The item's material variant: the game asks for the shell's material under
    /// chara/equipment/e{set}/material/v{Variant}/.</param>
    public readonly record struct Identity(ulong ItemId, int ModelSet, int Variant);

    /// <summary>
    /// The resolved carrier is the preferred pair itself, not the lowest-row fallback a patch could leave. Only the
    /// preferred pair is ever taken over when Proteus did not equip it: the fallback is a widely worn real item.
    /// </summary>
    public static bool IsPreferred(Identity g) => g.ModelSet == PreferredModelSet && g.Variant == PreferredVariant;

    /// <summary>The carrier's English name, for the tooltip when the client's sheet cannot be read.</summary>
    public const string PreferredName = "Gold Eyepatch (Right)";

    private static readonly object Gate = new();
    private static Identity? cached;
    private static string? cachedName;
    private static System.Collections.Generic.HashSet<int>? cachedSets;
    private static bool warned;

    /// <summary>
    /// Every facewear model set from the Glasses sheet, which tells a facewear "_met" from head gear sharing the
    /// same path. Null if the sheet isn't readable yet, so the caller skips filtering. Cached.
    /// </summary>
    public static System.Collections.Generic.HashSet<int>? FacewearModelSets(IDataManager data)
    {
        lock (Gate)
        {
            if (cachedSets != null) return cachedSets;
            try
            {
                var sheet = data.GetExcelSheet<Glasses>();
                if (sheet == null) return null;
                var sets = new System.Collections.Generic.HashSet<int>();
                foreach (var row in sheet)
                {
                    int set = (int)row.Model & 0xFFFF;   // Model packs set | variant<<16
                    if (set > 0) sets.Add(set);
                }
                if (sets.Count == 0) return null;
                cachedSets = sets;
                return cachedSets;
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// The chosen (item id, model set), or null if the Glasses sheet is unavailable/empty. Locked (called from
    /// two threads) and memoised on success only, so an early call does not disable the feature.
    /// </summary>
    public static Identity? Resolve(IDataManager data, IPluginLog log)
    {
        lock (Gate)
        {
            if (cached is { } hit) return hit;
            try
            {
                var sheet = data.GetExcelSheet<Glasses>();
                if (sheet == null)
                {
                    WarnOnce(log, "Glasses sheet unavailable");
                    return null;
                }

                // The Model column packs set | variant<<16, like equipment ItemModelMain.
                static (int Set, int Variant) Unpack(Glasses row)
                    => ((int)row.Model & 0xFFFF, ((int)row.Model >> 16) & 0xFFFF);

                // The preferred pair; the lowest row with a model only if a patch ever drops it.
                var rows = sheet.OrderBy(r => r.RowId).ToList();
                var pick = rows.FirstOrDefault(r => Unpack(r) == (PreferredModelSet, PreferredVariant));
                bool preferred = pick.RowId != 0;
                if (!preferred)
                    pick = rows.FirstOrDefault(r => Unpack(r).Set > 0);

                if (pick.RowId != 0)
                {
                    var (set, variant) = Unpack(pick);
                    cached = new Identity(pick.RowId, set, variant);
                    log.Information("[Proteus] invisible glasses: using item #{0} (set e{1:D4}, variant v{2:D4}){3}",
                        pick.RowId, set, variant,
                        preferred ? "" : $" — e{PreferredModelSet:D4} v{PreferredVariant:D4} not found, fell back to the lowest row");
                    return cached;
                }
                WarnOnce(log, "no Glasses row with a model found");
                return null;
            }
            catch (System.Exception ex)
            {
                WarnOnce(log, $"sheet read failed: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// The carrier's name as the game client shows it (its language), for the option's tooltip; the English
    /// <see cref="PreferredName"/> when the sheet cannot be read. Cached once read.
    /// </summary>
    public static string CarrierName(IDataManager data, IPluginLog log)
    {
        if (Resolve(data, log) is not { } g) return PreferredName;
        lock (Gate)
        {
            if (cachedName != null) return cachedName;
            string? sheetName = null;
            try
            {
                if (data.GetExcelSheet<Glasses>()?.GetRowOrDefault((uint)g.ItemId) is { } row)
                    sheetName = row.Name.ExtractText();
            }
            catch { /* the fallback below */ }
            var name = CarrierNameOr(sheetName);
            if (!string.IsNullOrWhiteSpace(sheetName)) cachedName = name;
            return name;
        }
    }

    /// <summary>The sheet's name, or <see cref="PreferredName"/> when it is missing or blank.</summary>
    internal static string CarrierNameOr(string? sheetName)
        => string.IsNullOrWhiteSpace(sheetName) ? PreferredName : sheetName.Trim();

    private static void WarnOnce(IPluginLog log, string reason)
    {
        if (warned) return;
        warned = true;
        log.Warning("[Proteus] invisible glasses: {0} — will retry on a later composite", reason);
    }
}
