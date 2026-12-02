using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Proteus.Refit.Glb;

/// <summary>
/// The gear item a dyeable material was drawn by (KAN-42): its slot code and its set number (<c>e6197_top</c> → top,
/// 6197). The slot implies equipment or accessory. Only the ten slot codes the site groups by are listed.
/// </summary>
internal sealed record GlbGearItem(string Slot, int Id)
{
    /// <summary>solona-art's DYE_SLOTS, in the same order (the site's group order).</summary>
    internal static readonly string[] Slots = ["met", "top", "glv", "dwn", "sho", "ear", "nek", "wrs", "rir", "ril"];

    /// <summary>The model's item, or null for a slot outside <see cref="Slots"/> or a set number outside 1–9999.</summary>
    public static GlbGearItem? Of(GlbModel model)
    {
        if (!Slots.Contains(model.Slot, StringComparer.Ordinal) || model.SetTag.Length < 2
            || !int.TryParse(model.SetTag.AsSpan(1), System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out int id)
            || id is < 1 or > 9999)
            return null;
        return new GlbGearItem(model.Slot, id);
    }

    internal bool Valid => Slots.Contains(Slot, StringComparer.Ordinal) && Id is >= 1 and <= 9999;
}

/// <summary>
/// One <c>SOLONA_dye</c> entry: a glTF material, its rest and mask images, its dye channels, and the gear item that drew
/// it (null: unknown).
/// </summary>
internal sealed record GlbDyeEntry(int Material, int Rest, int Mask, int[] Channels, GlbGearItem? Item = null);

/// <summary>
/// The root <c>SOLONA_dye</c> extension (solona-art ADR 0004, "Format (the contract with Proteus)"):
/// <c>{"materials": [{"material", "rest", "mask", "channels", "item": {"slot", "id"}}]}</c>, sorted by material, listed
/// in <c>extensionsUsed</c> only (never <c>extensionsRequired</c>, so a viewer that doesn't know it ignores it). Only
/// indexes and the fixed slot codes, no other strings. <c>item</c> is on every entry or on none: an entry without an
/// item (a model on an unlisted slot) leaves every entry without one, so the site shows one group.
/// </summary>
internal static class GlbDyeExtension
{
    public const string Name = "SOLONA_dye";

    /// <summary>
    /// Write the extension into a GLB's JSON root; nothing when <paramref name="entries"/> is empty. An index out of range,
    /// or an item outside the rules (a slot not listed, an id outside 1–9999, two ids in one slot), throws
    /// <see cref="InvalidOperationException"/>, so a half-patched file is never written.
    /// </summary>
    public static void Write(JsonObject root, IReadOnlyList<GlbDyeEntry> entries)
    {
        if (entries.Count == 0) return;
        int images = root["images"] is JsonArray im ? im.Count : 0;
        int materials = root["materials"] is JsonArray ma ? ma.Count : 0;
        bool items = entries.All(e => e.Item != null);
        if (items)
        {
            if (entries.Any(e => !e.Item!.Valid)
                || entries.GroupBy(e => e.Item!.Slot).Any(g => g.Select(e => e.Item!.Id).Distinct().Count() > 1))
                throw new InvalidOperationException("dye item invalid (unlisted slot, id outside 1-9999, or two ids in one slot)");
        }
        var list = new JsonArray();
        foreach (var e in entries.OrderBy(e => e.Material))
        {
            if (e.Material < 0 || e.Material >= materials || e.Rest < 0 || e.Rest >= images || e.Mask < 0 || e.Mask >= images
                || e.Rest == e.Mask || e.Channels is not ([0] or [1] or [0, 1]))
                throw new InvalidOperationException("dye entry out of range");
            var node = new JsonObject
            {
                ["material"] = e.Material,
                ["rest"] = e.Rest,
                ["mask"] = e.Mask,
                ["channels"] = new JsonArray([.. e.Channels.Select(c => (JsonNode?)JsonValue.Create(c))]),
            };
            if (items) node["item"] = new JsonObject { ["slot"] = e.Item!.Slot, ["id"] = e.Item.Id };
            list.Add(node);
        }
        if (root["extensions"] is not JsonObject extensions) root["extensions"] = extensions = new JsonObject();
        extensions[Name] = new JsonObject { ["materials"] = list };
        if (root["extensionsUsed"] is not JsonArray used) root["extensionsUsed"] = used = new JsonArray();
        if (!used.Any(n => n?.GetValue<string>() == Name)) used.Add(Name);
    }
}
