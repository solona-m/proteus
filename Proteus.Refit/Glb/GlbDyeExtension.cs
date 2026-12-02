using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Proteus.Refit.Glb;

/// <summary>One <c>SOLONA_dye</c> entry: a glTF material, its rest and mask images, its dye channels.</summary>
internal sealed record GlbDyeEntry(int Material, int Rest, int Mask, int[] Channels);

/// <summary>
/// The root <c>SOLONA_dye</c> extension (solona-art ADR 0004, "Format (the contract with Proteus)"):
/// <c>{"materials": [{"material", "rest", "mask", "channels"}]}</c>, sorted by material, listed in <c>extensionsUsed</c>
/// only (never <c>extensionsRequired</c>, so a viewer that doesn't know it ignores it). Only indexes, no strings.
/// </summary>
internal static class GlbDyeExtension
{
    public const string Name = "SOLONA_dye";

    /// <summary>
    /// Write the extension into a GLB's JSON root; nothing when <paramref name="entries"/> is empty. An index out of range
    /// throws <see cref="InvalidOperationException"/>, so a half-patched file is never written.
    /// </summary>
    public static void Write(JsonObject root, IReadOnlyList<GlbDyeEntry> entries)
    {
        if (entries.Count == 0) return;
        int images = root["images"] is JsonArray im ? im.Count : 0;
        int materials = root["materials"] is JsonArray ma ? ma.Count : 0;
        var list = new JsonArray();
        foreach (var e in entries.OrderBy(e => e.Material))
        {
            if (e.Material < 0 || e.Material >= materials || e.Rest < 0 || e.Rest >= images || e.Mask < 0 || e.Mask >= images
                || e.Rest == e.Mask || e.Channels is not ([0] or [1] or [0, 1]))
                throw new InvalidOperationException("dye entry out of range");
            list.Add(new JsonObject
            {
                ["material"] = e.Material,
                ["rest"] = e.Rest,
                ["mask"] = e.Mask,
                ["channels"] = new JsonArray([.. e.Channels.Select(c => (JsonNode?)JsonValue.Create(c))]),
            });
        }
        if (root["extensions"] is not JsonObject extensions) root["extensions"] = extensions = new JsonObject();
        extensions[Name] = new JsonObject { ["materials"] = list };
        if (root["extensionsUsed"] is not JsonArray used) root["extensionsUsed"] = used = new JsonArray();
        if (!used.Any(n => n?.GetValue<string>() == Name)) used.Add(Name);
    }
}
