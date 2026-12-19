using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Proteus.Services;

/// <summary>
/// Which parts of a garment its own skin reaches, judged on the bodies it was made for: the skin gate for a garment
/// kept on the body it was made on while another part goes onto another body (see <see cref="StudioPartBodies.Lifts"/>).
/// <para/>
/// That refit was measured only where the moved part claims none of the garment's skin — a sweater dress whose skin is
/// all its chest's. A garment whose skin really runs down the legs (a full-body dress, a swimsuit's thighs) would have
/// the legs claim some, and that has not been measured; such a garment stays as it was.
/// <para/>
/// The rule is the rebuild's own, word for word (<c>BodyRetarget.Rebuild</c>, "Every slot the mesh really spans"): a
/// slot claims a skin mesh when most of it lies on that slot's body, or when at least <see cref="BodyRetarget.SpanShare"/>
/// of it lies on that slot's body and on no other. The rebuild judges the laid model on the new bodies; this judges the
/// garment as authored on the bodies it was made for, as <c>BodyRetarget.SwappedSkinMeshes</c> does. Every skin mesh is
/// counted, even one the swap would keep whole: a part wrongly said to claim skin is only held, never refitted wrong.
/// Read only; nothing is written.
/// </summary>
internal static class KeptOnOwnSkin
{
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
