using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Proteus.Services;

/// <summary>
/// Whether a garment kept on the body it was made on can send another part onto another body: the skin gate the
/// Studio's Body size tool asks through <see cref="Claim"/> (see <see cref="StudioPartBodies.Lifts"/>).
/// <para/>
/// That refit was measured only where the moved part takes none of the garment's skin: a sweater dress whose skin is
/// all its chest's, measured against refitting onto one body. A garment with skin down its legs is held, by either of
/// two rules:
/// <list type="bullet">
/// <item>the rebuild's own span rule, word for word (<see cref="SpannedSlots"/>), judged on the garment as authored on
/// the bodies it was made for;</item>
/// <item>any skin triangle below the made-for chest's waist line (<see cref="SkinBelowWaist"/>), whatever the span rule
/// says.</item>
/// </list>
/// The second is there because the first alone is not enough: Black Ivy's skin lies on neither made-for file, the span
/// rule gives its legs none, and its kept-on-own refit keeps and poses that skin with folds in the legs (measured
/// 2026-12-19). Skin in the band around the waist line is not counted: the sweater dress has some there.
/// <para/>
/// Every doubt holds: a file that cannot be read, a garment led by another part than its chest, or any failure. A part
/// wrongly held is only held, never refitted wrong. Read only; nothing is written.
/// </summary>
internal static class KeptOnOwnSkin
{
    /// <summary>The half-height of the band around the made-for chest's waist line whose skin is not counted.</summary>
    internal const float WaistBand = 0.06f;

    /// <summary>The fewest skin triangles below the waist line that hold a garment.</summary>
    internal const int LegsSkinFloor = 1;

    /// <summary>A part's skin claim: whether it takes some of the garment's skin, or why that could not be told.</summary>
    internal readonly record struct ClaimAnswer(bool Claims, string? Error);

    /// <summary>
    /// Whether <paramref name="partSlot"/>, moved onto another body while the garment's own <paramref name="primarySlot"/>
    /// stays on the body it was made on, takes some of the garment's skin. Each file is the whole .mdl: the garment, and
    /// the bodies its own part and the moved part were made for. Fails closed: an error is held, never lifted.
    /// </summary>
    internal static ClaimAnswer Claim(byte[]? garment, string primarySlot, byte[]? leadFile, string partSlot, byte[]? partFile)
    {
        try
        {
            if (partSlot == primarySlot) return new ClaimAnswer(false, $"the {partSlot} is the garment's own part");
            var g = Readable(garment, "the garment", out string? why);
            if (g == null) return new ClaimAnswer(false, why);
            var lead = Readable(leadFile, $"the body its {primarySlot} was made for", out why);
            if (lead == null) return new ClaimAnswer(false, why);
            var part = Readable(partFile, $"the body its {partSlot} was made for", out why);
            if (part == null) return new ClaimAnswer(false, why);
            // Only a chest-led garment was measured.
            if (primarySlot != "_top") return new ClaimAnswer(true, null);
            return new ClaimAnswer(SkinBelowWaist(g, lead) >= LegsSkinFloor
                                   || SpannedSlots(g, [(primarySlot, lead), (partSlot, part)]).Contains(partSlot), null);
        }
        catch (Exception e)
        {
            return new ClaimAnswer(false, e.Message);
        }
    }

    private static ModelParts? Readable(byte[]? bytes, string what, out string? why)
    {
        why = null;
        var m = bytes == null || bytes.Length == 0 ? null : ModelPartReader.Read(bytes);
        if (m == null || m.Positions.Length < 3) why = $"{what} could not be read";
        // A point that is not a number would put the waist line, or a skin triangle, nowhere: never lifted on one.
        else if (!m.Positions.All(float.IsFinite)) why = $"{what} has a point that is not a number";
        return why == null ? m : null;
    }

    /// <summary>
    /// The garment's skin triangles whose authored centroid lies below <paramref name="madeForChest"/>'s waist line: its
    /// lowest point, less <see cref="WaistBand"/>.
    /// </summary>
    internal static int SkinBelowWaist(ModelParts garment, ModelParts madeForChest)
    {
        float lowest = float.MaxValue;
        for (int i = 1; i < madeForChest.Positions.Length; i += 3) lowest = MathF.Min(lowest, madeForChest.Positions[i]);
        float line = lowest - WaistBand;
        int below = 0;
        foreach (var part in garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material)))
            for (int i = 0; i + 2 < part.Triangles.Length; i += 3)
            {
                float y = (garment.Positions[part.Triangles[i] * 3 + 1] + garment.Positions[part.Triangles[i + 1] * 3 + 1]
                           + garment.Positions[part.Triangles[i + 2] * 3 + 1]) / 3f;
                if (y < line) below++;
            }
        return below;
    }

    /// <summary>The slots, among <paramref name="sources"/>, that claim some of the garment's skin.</summary>
    /// <param name="sources">Each slot with the body model it was made for (its "made for" file).</param>
    internal static IReadOnlySet<string> SpannedSlots(ModelParts garment, IReadOnlyList<(string Slot, ModelParts Source)> sources)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        if (sources.Count == 0) return claimed;
        var surfaces = sources.Select(s => new BodySurface(s.Source, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(s.Source))))
                              .ToList();
        foreach (var mesh in garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                          .GroupBy(p => p.Mesh))
        {
            var verts = mesh.SelectMany(p => p.Triangles).Distinct().ToList();
            if (verts.Count == 0) continue;
            var on = new bool[surfaces.Count][];
            for (int s = 0; s < surfaces.Count; s++)
                on[s] = verts.Select(v => !surfaces[s].IsEmpty && surfaces[s].Nearest(At(garment, v), BodyRetarget.SwapOnBody, out _))
                             .ToArray();
            int best = -1, bestCount = 0;
            for (int s = 0; s < surfaces.Count; s++)
            {
                int count = on[s].Count(b => b);
                if (count > bestCount) { bestCount = count; best = s; }
            }
            if (best < 0) continue;
            claimed.Add(sources[best].Slot);
            for (int s = 0; s < surfaces.Count && surfaces.Count > 1; s++)
            {
                if (s == best) continue;
                int only = 0;
                for (int i = 0; i < verts.Count; i++)
                {
                    if (!on[s][i]) continue;
                    bool elsewhere = false;
                    for (int o = 0; o < surfaces.Count && !elsewhere; o++) elsewhere = o != s && on[o][i];
                    if (!elsewhere) only++;
                }
                if (only >= verts.Count * BodyRetarget.SpanShare) claimed.Add(sources[s].Slot);
            }
        }
        return claimed;
    }

    private static Vector3 At(ModelParts m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);
}
