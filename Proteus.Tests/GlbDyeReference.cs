using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The site side of the <c>SOLONA_dye</c> contract (solona-art ADR 0004), in C#: <see cref="Composite"/> is an exact
/// port of static/js/site.js's <c>composite()</c> for one texel, and <see cref="Check"/> the rules of scripts/models.py's
/// <c>dye()</c> and <c>dye_image_ok</c>, so CI holds the exporter to what the site accepts and shows.
/// </summary>
internal static class GlbDyeReference
{
    /// <summary>site.js's DYE_TEXELS and models.py's DYE_TEXELS.</summary>
    internal const long DyeTexels = 4L * 2048 * 2048;

    private static readonly float[] Lin = Enumerable.Range(0, 256).Select(i =>
    {
        double c = i / 255.0;
        return (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
    }).ToArray();

    private static readonly byte[] Srgb = Enumerable.Range(0, 4096).Select(j =>
    {
        double v = j / 4095.0;
        return (byte)Math.Round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055),
                                MidpointRounding.AwayFromZero);
    }).ToArray();

    private static float[]? Stain(string? rgb)
        => rgb == null ? null
         : [Lin[Convert.ToInt32(rgb[1..3], 16)], Lin[Convert.ToInt32(rgb[3..5], 16)], Lin[Convert.ToInt32(rgb[5..7], 16)]];

    /// <summary>
    /// One texel as the page draws it: <paramref name="rest"/>, <paramref name="mask"/> and (for a two-channel material)
    /// <paramref name="orig"/>, the base texel, as sRGB bytes; <paramref name="s0"/>/<paramref name="s1"/> the chosen
    /// stains (#rrggbb, null: undyed) for the material's <paramref name="channels"/>.
    /// </summary>
    internal static (byte R, byte G, byte B) Composite(byte[] rest, byte[]? orig, byte[] mask, string? s0, string? s1,
                                                       int[] channels)
    {
        var d0 = channels.Contains(0) ? Stain(s0) : null;
        var d1 = channels.Contains(1) ? Stain(s1) : null;
        bool two = channels.Length == 2;
        bool u0 = two && d0 == null, u1 = two && d1 == null;
        double R = mask[0] / 255.0, G = mask[1] / 255.0, B = mask[2] / 255.0;
        double back = (u0 ? R : 0) + (u1 ? G : 0), share = back > 0 ? back / (R + G) : 0;
        var o = new byte[3];
        for (int k = 0; k < 3; k++)
        {
            double v = Lin[rest[k]];
            if (d0 != null) v += R * d0[k] * B;
            if (d1 != null) v += G * d1[k] * B;
            if (share != 0) v += share * Math.Max(0, Lin[orig![k]] - Lin[rest[k]]);
            o[k] = Srgb[v >= 1 ? 4095 : v > 0 ? (int)Math.Round(v * 4095, MidpointRounding.AwayFromZero) : 0];
        }
        return (o[0], o[1], o[2]);
    }

    internal sealed record Entry(int Material, int Rest, int Mask, int[] Channels, (string Slot, int Id)? Item = null);

    /// <summary>models.py's DYE_SLOTS and site.js's: the gear item slot codes an entry's <c>item</c> may carry.</summary>
    internal static readonly string[] DyeSlots = ["met", "top", "glv", "dwn", "sho", "ear", "nek", "wrs", "rir", "ril"];

    /// <summary>An image's PNG bytes as stored in the GLB.</summary>
    internal static byte[] ImageBytes(GlbFile glb, int image)
        => glb.ViewBytes(glb.Root.GetProperty("images")[image].GetProperty("bufferView").GetInt32()).ToArray();

    /// <summary>A PNG's IHDR: width, height, bit depth, colour type.</summary>
    internal static (int W, int H, int Depth, int ColourType) Ihdr(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        int Be(int at) => (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
        return (Be(16), Be(20), png[24], png[25]);
    }

    /// <summary>
    /// The file's dye entries, every <c>models.py</c> rule asserted: the extension at the root, in extensionsUsed and not
    /// extensionsRequired; exact keys and integer indexes; an optional <c>item</c> of exactly {slot, id}, slot one of
    /// <see cref="DyeSlots"/>, id 1–9999, on every entry or none and one id per slot (KAN-42); channels [0], [1] or [0, 1]; rest ≠ mask, each image in one
    /// entry only and no texture's source, one entry per material; the material's base texture through texCoord 0;
    /// 8-bit PNGs, mask colour type 2, rest 2 or 6 (6 whenever the material isn't OPAQUE), both the base's size; the
    /// decoded texels (rest + mask, plus the base for two channels) within <see cref="DyeTexels"/>. No dye at all is [].
    /// </summary>
    internal static List<Entry> Check(GlbFile glb)
    {
        var root = glb.Root;
        bool declared = root.TryGetProperty("extensionsUsed", out var used)
                        && used.EnumerateArray().Any(e => e.GetString() == "SOLONA_dye");
        bool present = root.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("SOLONA_dye", out _);
        Assert.Equal(declared, present);
        if (root.TryGetProperty("extensionsRequired", out var req))
            Assert.DoesNotContain("SOLONA_dye", req.EnumerateArray().Select(e => e.GetString()));
        if (!present) return [];

        var dye = ext.GetProperty("SOLONA_dye");
        Assert.Equal(["materials"], dye.EnumerateObject().Select(p => p.Name));
        var materials = glb.Materials;
        int images = glb.ImageCount;
        var sources = root.TryGetProperty("textures", out var tx)
            ? tx.EnumerateArray().Select(t => t.GetProperty("source").GetInt32()).ToHashSet() : [];
        var entries = new List<Entry>();
        var seenImages = new HashSet<int>();
        var seenMaterials = new HashSet<int>();
        long texels = 0;
        foreach (var e in dye.GetProperty("materials").EnumerateArray())
        {
            var keys = e.EnumerateObject().Select(p => p.Name).Order().ToArray();
            (string Slot, int Id)? item = null;
            if (keys.Contains("item"))
            {
                Assert.Equal(new[] { "channels", "item", "mask", "material", "rest" }, keys);
                var it = e.GetProperty("item");
                Assert.Equal(new[] { "id", "slot" }, it.EnumerateObject().Select(p => p.Name).Order());
                Assert.Equal(JsonValueKind.String, it.GetProperty("slot").ValueKind);
                Assert.Equal(JsonValueKind.Number, it.GetProperty("id").ValueKind);
                string slot = it.GetProperty("slot").GetString()!;
                Assert.Contains(slot, DyeSlots);
                Assert.True(it.GetProperty("id").TryGetInt32(out int id), "item id not an integer");
                Assert.InRange(id, 1, 9999);
                item = (slot, id);
            }
            else Assert.Equal(new[] { "channels", "mask", "material", "rest" }, keys);
            foreach (var key in new[] { "material", "rest", "mask" })
                Assert.Equal(JsonValueKind.Number, e.GetProperty(key).ValueKind);
            int m = e.GetProperty("material").GetInt32(), rest = e.GetProperty("rest").GetInt32(), mask = e.GetProperty("mask").GetInt32();
            var ch = e.GetProperty("channels").EnumerateArray().Select(c => c.GetInt32()).ToArray();
            Assert.True(ch is [0] or [1] or [0, 1], "channels " + string.Join(",", ch));
            Assert.InRange(m, 0, materials.Length - 1);
            Assert.InRange(rest, 0, images - 1);
            Assert.InRange(mask, 0, images - 1);
            Assert.NotEqual(rest, mask);
            Assert.True(seenImages.Add(rest) && seenImages.Add(mask), "an image in two entries");
            Assert.True(seenMaterials.Add(m), "two entries for one material");
            Assert.DoesNotContain(rest, sources);
            Assert.DoesNotContain(mask, sources);

            var bct = materials[m].GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture");
            Assert.Equal(0, bct.TryGetProperty("texCoord", out var tc) ? tc.GetInt32() : 0);
            int baseImage = root.GetProperty("textures")[bct.GetProperty("index").GetInt32()].GetProperty("source").GetInt32();
            var b = Ihdr(ImageBytes(glb, baseImage));
            var r = Ihdr(ImageBytes(glb, rest));
            var k = Ihdr(ImageBytes(glb, mask));
            bool opaque = !materials[m].TryGetProperty("alphaMode", out var am) || am.GetString() == "OPAQUE";
            Assert.Equal(8, r.Depth);
            Assert.Equal(8, k.Depth);
            Assert.Equal(2, k.ColourType);
            Assert.Equal(opaque ? 2 : 6, r.ColourType);
            Assert.Equal((b.W, b.H), (r.W, r.H));
            Assert.Equal((b.W, b.H), (k.W, k.H));
            texels += (long)b.W * b.H * (ch.Length == 2 ? 3 : 2);
            entries.Add(new Entry(m, rest, mask, ch, item));
        }
        Assert.InRange(texels, 1, DyeTexels);
        // Every entry carries an item or none does; one id per slot.
        Assert.True(entries.All(x => x.Item != null) || entries.All(x => x.Item == null), "item on some entries only");
        Assert.All(entries.Where(x => x.Item != null).GroupBy(x => x.Item!.Value.Slot),
                   g => Assert.Single(g.Select(x => x.Item!.Value.Id).Distinct()));
        return entries;
    }

    /// <summary>An image decoded to its own components (3 for RGB, 4 for RGBA).</summary>
    internal static (byte[] Data, int W, int H, int Components) Decode(GlbFile glb, int image)
    {
        var png = ImageBytes(glb, image);
        var c = Ihdr(png).ColourType == 2 ? StbImageSharp.ColorComponents.RedGreenBlue : StbImageSharp.ColorComponents.RedGreenBlueAlpha;
        var img = StbImageSharp.ImageResult.FromMemory(png, c);
        return (img.Data, img.Width, img.Height, c == StbImageSharp.ColorComponents.RedGreenBlue ? 3 : 4);
    }
}
