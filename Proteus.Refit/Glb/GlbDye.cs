using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;

namespace Proteus.Refit.Glb;

/// <summary>
/// A default dye for a dyeable material whose undyed colours are pure white (Fireworks: every row white, its red and its
/// print only ever coming from the game's dye). The game dyes through stain templates, which are game data the exporter
/// never reads; this stands in with one flat stain colour, FFXIV's Dalamud Red, on dye channel 0 alone, so a print on
/// channel 1 stays white. Every other material bakes undyed, exactly as authored.
/// <para/>
/// That default dye now applies only to a material that carries no <c>SOLONA_dye</c> entry (<c>--no-dye</c>, or past the
/// dye budget): a material with dye masks (<see cref="GlbDyeMask"/>) bakes its base undyed, and the site's picker dyes it.
/// <para/>
/// Dye rows are read as Penumbra's <c>ColorDyeTableRow</c> lays them out: diffuse flag bit 0, template bits 16–26,
/// channel bits 27–28.
/// </summary>
internal static class GlbDye
{
    /// <summary>Dalamud Red as the game's Stain sheet lists it (sRGB #781A1A).</summary>
    public static readonly (byte R, byte G, byte B) DefaultDyeSrgb = (120, 26, 26);

    /// <summary><see cref="DefaultDyeSrgb"/> in linear, as the bake lerps.</summary>
    public static readonly Vector3 DefaultDyeLinear = new(
        GlbMaterialBaker.Linear(DefaultDyeSrgb.R), GlbMaterialBaker.Linear(DefaultDyeSrgb.G), GlbMaterialBaker.Linear(DefaultDyeSrgb.B));

    public static bool Diffuse(uint row) => (row & 0x1) != 0;

    public static int Template(uint row) => (int)((row >> 16) & 0x7FF);

    public static int Channel(uint row) => (int)((row >> 27) & 0x3);

    /// <summary>A row the dye recolours: its diffuse is dyed, from a real template.</summary>
    public static bool Dyeable(uint row) => Diffuse(row) && Template(row) != 0;

    /// <summary>The site's dye channel (0 or 1) a row is dyed on, or null: not dyeable, or on channel 2 or 3.</summary>
    public static int? DyedChannel(uint row) => Dyeable(row) && Channel(row) is var c and <= 1 ? c : null;

    /// <summary>The site's dye channels of the sampled rows: a row past the dye table counts as undyed.</summary>
    public static SortedSet<int> Channels(uint[] dye, IReadOnlySet<int> sampled)
    {
        var channels = new SortedSet<int>();
        foreach (int r in sampled)
            if (r < dye.Length && DyedChannel(dye[r]) is { } c) channels.Add(c);
        return channels;
    }

    /// <summary>
    /// The sub-rows (0–31) the bake actually samples: per <c>_id</c> texel its pair by <see cref="ContentIndexTexture.RowOf"/>,
    /// sub-row A when green is above 0 and B when below 255, as the per-texel lerp weighs them. No <c>_id</c>: pair 1 A.
    /// </summary>
    public static HashSet<int> SampledRows(byte[]? id, int pixels)
    {
        var rows = new HashSet<int>();
        if (id == null)
        {
            rows.Add(0);
            return rows;
        }
        for (int p = 0; p < pixels && rows.Count < 32; p++)
        {
            int pair = ContentIndexTexture.RowOf(id[p * 4]);
            byte g = id[p * 4 + 1];
            if (g > 0) rows.Add((pair - 1) * 2);
            if (g < 255) rows.Add((pair - 1) * 2 + 1);
        }
        return rows;
    }

    /// <summary>
    /// Whether the default dye applies: the material names no base/diffuse texture, every sampled row is diffuse white,
    /// and it carries at least one dyeable row.
    /// </summary>
    public static bool ShouldDye(GearMaterialWriter.TableRow[] table, uint[]? dye, IReadOnlySet<int> sampled, bool namesDiffuse)
    {
        if (namesDiffuse || dye == null || !dye.Any(Dyeable)) return false;
        static bool White(Vector3 d) => float.IsFinite(d.X + d.Y + d.Z) && d.X >= 0.999f && d.Y >= 0.999f && d.Z >= 0.999f;
        return sampled.All(r => r < table.Length && White(table[r].Diffuse));
    }

    /// <summary>A copy of the table with every dyeable channel-0 row's diffuse set to the default dye; nothing else changed.</summary>
    public static GearMaterialWriter.TableRow[] Apply(GearMaterialWriter.TableRow[] table, uint[] dye)
    {
        var copy = (GearMaterialWriter.TableRow[])table.Clone();
        for (int i = 0; i < copy.Length && i < dye.Length; i++)
            if (Dyeable(dye[i]) && Channel(dye[i]) == 0)
                copy[i] = copy[i] with { Diffuse = DefaultDyeLinear };
        return copy;
    }
}
