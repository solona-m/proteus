using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;

namespace Proteus.Refit.Glb;

/// <summary>
/// A dyeable material's two dye pictures (PNG) and the site's dye channels it carries ([0], [1] or [0, 1]), with what the
/// dye budget charges for them: <paramref name="ChargeKey"/> (the .mtrl content's SHA-256) and <paramref name="Texels"/>,
/// so another gear item drawing the same bake is charged without baking again (KAN-42).
/// </summary>
internal sealed record GlbDyeMaps(byte[] Rest, byte[] Mask, int[] Channels, string ChargeKey, long Texels)
{
    public bool SameAs(GlbDyeMaps? other)
        => other != null && Rest.AsSpan().SequenceEqual(other.Rest) && Mask.AsSpan().SequenceEqual(other.Mask)
           && Channels.AsSpan().SequenceEqual(other.Channels);
}

/// <summary>
/// The <c>SOLONA_dye</c> pictures of one material (solona-art ADR 0004), filled texel by texel inside the bake's own loop:
/// <list type="bullet">
/// <item>mask (8-bit RGB): R = how much of the texel's colour comes from channel-0 dyeable rows, G the same for channel 1,
/// as the exact integers g·[A dyed] + (255 − g)·[B dyed] of the bake's sub-row blend (g the <c>_id</c> green; without an
/// <c>_id</c>, row 0 at 255); B = the linear base-texture multiplier: the Rec.709 luminance of the linear diffuse texel,
/// 255 without a diffuse texture.</item>
/// <item>rest (8-bit sRGB): the same blend with the dyed rows' diffuse taken out, times the diffuse texture per channel,
/// through the same <c>Vector3.Lerp</c> and sRGB conversion as the base, so wherever R = G = 0 it is the base byte for
/// byte. RGB for an OPAQUE material, else RGBA carrying the base's alpha.</item>
/// </list>
/// The page composites <c>lin(rest) + Σ w_c·S_c·B</c>. That gives back the undyed bake exactly (within rounding) only
/// for a material without a diffuse texture or with a grey one, and one colour per dyed channel; a coloured diffuse
/// texture loses its hue under a dye (B is a luminance), and a linear 8-bit B bands in very dark values. Both accepted
/// for the first version.
/// </summary>
internal sealed class GlbDyeMask(int pixels)
{
    private readonly byte[] rest = new byte[pixels * 4];
    private readonly byte[] mask = new byte[pixels * 3];

    /// <summary>
    /// Texel <paramref name="p"/>: rows <paramref name="a"/> (weight <paramref name="weightA"/> of 255) and
    /// <paramref name="b"/> (the rest of 255), on dye channels <paramref name="chA"/> / <paramref name="chB"/> (null:
    /// undyed); <paramref name="w"/> is the bake's own float weight, <paramref name="dif"/> the fitted diffuse RGBA.
    /// </summary>
    public void Add(int p, in GearMaterialWriter.TableRow a, in GearMaterialWriter.TableRow b, float w, int weightA,
                    int? chA, int? chB, byte[]? dif)
    {
        int weightB = 255 - weightA;
        int r = (chA == 0 ? weightA : 0) + (chB == 0 ? weightB : 0);
        int g = (chA == 1 ? weightA : 0) + (chB == 1 ? weightB : 0);
        var colour = GlbMaterialBaker.NonNegativeFinite(Vector3.Lerp(chB != null ? Vector3.Zero : b.Diffuse,
                                                                     chA != null ? Vector3.Zero : a.Diffuse, w));
        byte multiplier = 255;
        if (dif != null)
        {
            var d = new Vector3(GlbMaterialBaker.ToLinear(dif[p * 4]), GlbMaterialBaker.ToLinear(dif[p * 4 + 1]),
                                GlbMaterialBaker.ToLinear(dif[p * 4 + 2]));
            colour *= d;
            multiplier = GlbMaterialBaker.Byte8(0.2126f * d.X + 0.7152f * d.Y + 0.0722f * d.Z);
        }
        rest[p * 4] = GlbMaterialBaker.ToSrgb8(colour.X);
        rest[p * 4 + 1] = GlbMaterialBaker.ToSrgb8(colour.Y);
        rest[p * 4 + 2] = GlbMaterialBaker.ToSrgb8(colour.Z);
        rest[p * 4 + 3] = 255;
        mask[p * 3] = (byte)r;
        mask[p * 3 + 1] = (byte)g;
        mask[p * 3 + 2] = multiplier;
    }

    /// <summary>The rest's alpha: the base's own alpha byte for every texel.</summary>
    public void SetAlpha(byte[] baseRgba)
    {
        for (int p = 0; p * 4 + 3 < rest.Length; p++) rest[p * 4 + 3] = baseRgba[p * 4 + 3];
    }

    /// <summary>Both pictures as PNG: the rest RGB when the material's final alpha mode is OPAQUE, RGBA otherwise.</summary>
    public GlbDyeMaps Encode((int W, int H) size, bool opaque, IEnumerable<int> channels, string chargeKey, long texels)
    {
        byte[] restPng;
        if (opaque)
        {
            var rgb = new byte[pixels * 3];
            for (int p = 0; p < pixels; p++)
            {
                rgb[p * 3] = rest[p * 4]; rgb[p * 3 + 1] = rest[p * 4 + 1]; rgb[p * 3 + 2] = rest[p * 4 + 2];
            }
            restPng = GlbMaterialBaker.Png(rgb, size, StbImageWriteSharp.ColorComponents.RedGreenBlue);
        }
        else restPng = GlbMaterialBaker.Png(rest, size, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        return new GlbDyeMaps(restPng, GlbMaterialBaker.Png(mask, size, StbImageWriteSharp.ColorComponents.RedGreenBlue),
                              channels.ToArray(), chargeKey, texels);
    }
}
