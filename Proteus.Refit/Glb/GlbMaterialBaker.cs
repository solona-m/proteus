using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Proteus.Services;
using Proteus.Services.Matcap;

namespace Proteus.Refit.Glb;

internal enum GlbMaterialKind { Baked, Mannequin, Fallback, Omit }

internal enum GlbAlpha { Opaque, Mask, Blend }

/// <summary>
/// One material ready for glTF: PNG maps (or null for a factor alone) and its factors. Base colour and emissive PNGs are
/// sRGB, metallic-roughness (G roughness, B metalness) and normal linear, as glTF reads them.
/// </summary>
internal sealed record BakedMaterial(
    GlbMaterialKind Kind,
    byte[]? BaseColor, Vector4 BaseFactor,
    byte[]? MetallicRoughness, float Metallic, float Roughness,
    byte[]? Normal,
    byte[]? Emissive, Vector3 EmissiveFactor, float EmissiveStrength,
    GlbAlpha Alpha, float Cutoff, bool DoubleSided,
    GlbDyeMaps? Dye = null)
{
    /// <summary>A material the pack doesn't ship, can't be read, or is past a cap: flat grey.</summary>
    public static readonly BakedMaterial Fallback = Flat(GlbMaterialKind.Fallback, new Vector4(0.6f, 0.6f, 0.6f, 1f));

    /// <summary>Body skin, nails and undergarments: one flat warm flesh tone (sRGB #E0AC8F, stored linear), never the
    /// pack's skin textures.</summary>
    public static readonly BakedMaterial Mannequin = Flat(GlbMaterialKind.Mannequin, new Vector4(
        GlbMaterialBaker.Linear(GlbMaterialBaker.FleshSrgb.R), GlbMaterialBaker.Linear(GlbMaterialBaker.FleshSrgb.G),
        GlbMaterialBaker.Linear(GlbMaterialBaker.FleshSrgb.B), 1f));

    /// <summary>A body-namespace part that is left out of the GLB (genitals, pubic hair, piercings, anything unrecognised).</summary>
    public static readonly BakedMaterial Omit = Flat(GlbMaterialKind.Omit, Vector4.One);

    private static BakedMaterial Flat(GlbMaterialKind kind, Vector4 colour)
        => new(kind, null, colour, null, 0f, 0.8f, null, null, Vector3.Zero, 1f, GlbAlpha.Opaque, 0.5f, true);
}

/// <summary>
/// The run's material and decoded-pixel allowance (<see cref="GlbLimits"/>); past either, materials fall back. Also the
/// dye-picture allowance (<see cref="GlbLimits.MaxDyeTexels"/>) and whether dye masks are written at all
/// (<paramref name="dye"/>, false for <c>--no-dye</c>).
/// </summary>
internal sealed class GlbBakeBudget(GlbLimits limits, bool dye = true)
{
    private readonly Dictionary<string, bool> dyeVerdicts = new(StringComparer.Ordinal);

    public int Materials { get; private set; }
    public long Pixels { get; private set; }
    public long DyeTexels { get; private set; }

    /// <summary>Whether dye masks are written at all.</summary>
    public bool Dye => dye;

    /// <summary>
    /// Distinct (dyeable material content, gear item) pairs refused for the dye budget. It can over-count one that never
    /// draws a triangle (no geometry, or a model that fails to read): harmless, since it only feeds the stderr suggestion.
    /// </summary>
    public int DyeLeftOut { get; private set; }

    /// <summary>The key a material's dye pictures are charged under: the SHA-256 of its .mtrl bytes, as hex.</summary>
    public static string ChargeKey(byte[] mtrl) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(mtrl));

    public bool TakeMaterial() => ++Materials <= limits.MaxMaterials;

    public bool TakePixels(long pixels)
    {
        if (Pixels + pixels > limits.MaxDecodedPixels) return false;
        Pixels += pixels;
        return true;
    }

    /// <summary>
    /// Dye pictures of <paramref name="texels"/> for the material whose content key is <paramref name="chargeKey"/>
    /// (<see cref="ChargeKey"/>) on gear item <paramref name="item"/>, granted while the run's total stays within the cap,
    /// first come first served. Charged once per (identical content, item): texture paths inside a .mtrl resolve the same
    /// way for the whole run, so a byte-identical copy at another path on the same item bakes identically and gets the
    /// same verdict, granted or refused, without a second charge. The same content on another item is a second charge,
    /// since the site gets a second entry with its own pictures for it (KAN-42).
    /// </summary>
    public bool TakeDyeTexels(string chargeKey, long texels, GlbGearItem? item)
    {
        string key = chargeKey + "|" + (item == null ? "" : item.Slot + item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (dyeVerdicts.TryGetValue(key, out bool known)) return known;
        bool granted = DyeTexels + texels <= limits.MaxDyeTexels;
        if (granted) DyeTexels += texels;
        else DyeLeftOut++;
        dyeVerdicts[key] = granted;
        return granted;
    }
}

/// <summary>
/// Bakes one pack material into glTF PBR maps from the pack's own files, through the readers the plugin already has
/// (<see cref="MatcapMaterial.ReadHeader"/>, <see cref="TextureLoader.ParseMtrlBytes"/>, the BCn decode and resample of
/// <see cref="TextureLoader"/>, <see cref="GearMaterialWriter.ReadTable"/>, <see cref="ContentIndexTexture.RowOf"/>).
/// <para/>
/// Colour: per texel, the <c>_id</c> red picks a row pair (<see cref="ContentIndexTexture.RowOf"/>, rounded, as the
/// matcap row cut reads game ids) and its green the blend of sub-row A (255) against B (0); the two rows are lerped in
/// linear float, multiplied by the base texture when the material has one, and converted to sRGB once. Undyed: a textured
/// material sampling channel-0/1 dyeable rows also gets its <c>SOLONA_dye</c> pictures (<see cref="GlbDyeMask"/>) within
/// the dye budget, and only one without them, pure white and dyeable, gets the default dye (<see cref="GlbDye"/>). Dawntrail's characterlegacy.shpk reads its rows from the <c>_id</c> the
/// same way (its pixel shaders sample g_SamplerIndex .xy); only a legacy material without a usable <c>_id</c> falls back to the
/// normal's alpha (pair, weight 1), and that fallback is never dyed.
/// </summary>
internal static class GlbMaterialBaker
{
    /// <summary>
    /// Whether the game's <c>_n</c> green runs opposite to glTF's (+V up in tangent space). Set from
    /// <c>GlbLocal_BinormalHandedness</c>: a stored binormal agreeing with +dP/dv (V downward in both .mdl and glTF)
    /// means flip. Kept until measured.
    /// </summary>
    internal static readonly bool FlipNormalGreen = false;

    /// <summary>The mannequin's flat flesh tone, in sRGB.</summary>
    internal static readonly (byte R, byte G, byte B) FleshSrgb = (224, 172, 143);

    /// <summary>An sRGB byte as linear.</summary>
    internal static float Linear(byte v)
    {
        float c = v / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private const string Character = "character.shpk", Scroll = "characterscroll.shpk",
                         Legacy = "characterlegacy.shpk", Skin = "skin.shpk";

    private static readonly Regex BodyMaterialName = new(@"^mt_c\d{4}b\d{4}_[^/\\]*\.mtrl$",
                                                      RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// What a body-namespace material is, by name: the mannequin (skin, nails, fingers, undergarments) or left out
    /// (everything else: penis materials, pubic hair, piercings, unrecognised). Null for a material outside the body
    /// namespace, which is baked as gear.
    /// </summary>
    internal static BakedMaterial? BodyNamespace(string materialName)
    {
        var leaf = materialName.Replace('\\', '/');
        leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
        if (!BodyMaterialName.IsMatch(leaf) && !SecondSkinWriter.IsBodySkinMaterial(materialName)) return null;
        bool Has(string word) => leaf.Contains(word, StringComparison.OrdinalIgnoreCase);
        return SecondSkinWriter.IsBodySkinMaterial(materialName) || Has("skin") || Has("nail") || Has("finger")
               || Has("undies") || Has("smallclothes") || Has("underwear") || BodySurface.IsSmallclothes(leaf)
            ? BakedMaterial.Mannequin : BakedMaterial.Omit;
    }

    /// <summary>
    /// Bake the material at <paramref name="gamePath"/> (null: no gear material). Only <paramref name="readPackFile"/>
    /// is read from; a parse failure of the listed kinds falls back, anything else propagates (exit 1). Its dye pictures
    /// are charged to <paramref name="item"/>, the gear item of the piece that triggered the bake (KAN-42).
    /// </summary>
    public static BakedMaterial Bake(string? gamePath, Func<string, byte[]?> readPackFile, TextureLoader loader,
                                     IDataManager data, GlbBakeBudget budget, int maxTexture, GlbLimits limits,
                                     GlbGearItem? item = null)
    {
        if (limits.TouchGameData)
            try { data.FileExists("chara/common/texture/white.tex"); } catch (InvalidOperationException) { }
        if (gamePath == null) return BakedMaterial.Fallback;
        try
        {
            if (limits.MaterialFault?.Invoke(gamePath) is { } fault) throw fault;
            if (readPackFile(gamePath) is not { } mtrl) return BakedMaterial.Fallback;
            if (string.Equals(CharacterShaderUpgrade.ShaderOf(mtrl), Skin, StringComparison.OrdinalIgnoreCase))
                return BakedMaterial.Mannequin;
            if (!budget.TakeMaterial()) return BakedMaterial.Fallback;
            return BakeMaterial(mtrl, readPackFile, loader, budget, maxTexture, limits, item) ?? BakedMaterial.Fallback;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidDataException
                                      or EndOfStreamException or OverflowException or FormatException)
        {
            return BakedMaterial.Fallback;
        }
    }

    private sealed record Texture(byte[] Rgba, int Width, int Height);

    private static BakedMaterial? BakeMaterial(byte[] mtrl, Func<string, byte[]?> readPackFile, TextureLoader loader,
                                               GlbBakeBudget budget, int maxTexture, GlbLimits limits, GlbGearItem? item)
    {
        if (MatcapMaterial.ReadHeader(mtrl) is not { } header) return null;
        string shader = header.Shader.ToLowerInvariant();
        var paths = TextureLoader.ParseMtrlBytes(mtrl);
        var table = shader is Character or Scroll or Legacy ? GearMaterialWriter.ReadTable(mtrl) : null;

        bool overBudget = false;
        Texture? Load(string? path)
        {
            if (path == null || readPackFile(path) is not { Length: >= 80 } bytes) return null;
            int w = BitConverter.ToUInt16(bytes, 8), h = BitConverter.ToUInt16(bytes, 10);
            if (w == 0 || h == 0 || w > limits.MaxTextureSide || h > limits.MaxTextureSide) return null;
            if (!HoldsFirstMip(bytes, w, h)) return null;
            if (!budget.TakePixels((long)w * h)) { overBudget = true; return null; }
            return loader.LoadTexBytesAsRgba(bytes, "pack texture") is { } t && t.width > 0 && t.height > 0
                   && t.rgba.Length >= t.width * t.height * 4
                ? new Texture(t.rgba, t.width, t.height) : null;
        }

        var normal = Load(paths.Normal);
        var index = table != null && shader is Character or Scroll or Legacy ? Load(paths.Index) : null;
        var diffuse = Load(paths.Diffuse);
        if (overBudget) return null;

        uint flags = GearMaterialWriter.ShaderFlags(mtrl) ?? 0;
        var (alpha, cutoff, divide) = AlphaMode(shader, normal != null, header.AlphaThreshold,
                                                (flags & GearMaterialWriter.FlagTransparency) != 0);
        bool doubleSided = (flags & GearMaterialWriter.FlagHideBackfaces) == 0;

        // No colour table this exporter understands, or another shader: the base texture if any, else the flat grey.
        if (table == null)
        {
            // No base texture carries an alpha to blend by: a flat factor is never BLEND.
            if (diffuse == null)
                return BakedMaterial.Fallback with { Alpha = alpha == GlbAlpha.Blend ? GlbAlpha.Opaque : alpha, Cutoff = cutoff,
                                                     DoubleSided = doubleSided };
            var size0 = BakeSize(maxTexture, diffuse, normal);
            var d0 = Fit(diffuse, size0, ResampleFilter.Auto);
            var n0 = normal != null ? Fit(normal, size0, ResampleFilter.Auto) : null;
            var base0 = new byte[size0.W * size0.H * 4];
            for (int p = 0; p < size0.W * size0.H; p++)
            {
                base0[p * 4] = d0[p * 4]; base0[p * 4 + 1] = d0[p * 4 + 1]; base0[p * 4 + 2] = d0[p * 4 + 2];
                base0[p * 4 + 3] = alpha == GlbAlpha.Opaque || n0 == null ? (byte)255 : Opacity(n0[p * 4 + 2], divide);
            }
            // A divisor exists only where AlphaMode saw a normal map, so normal is set here.
            if (divide is { } dv0 && alpha == GlbAlpha.Blend && !Sheer(normal!, dv0)) (alpha, cutoff) = (GlbAlpha.Mask, 0.5f);
            return new BakedMaterial(GlbMaterialKind.Baked, Png(base0, size0), Vector4.One, null, 0f, 0.8f,
                                     n0 != null ? Png(NormalMap(n0), size0) : null, null, Vector3.Zero, 1f,
                                     alpha, cutoff, doubleSided);
        }

        bool legacy = shader == Legacy;
        bool emissiveOn = shader != Scroll;
        var size = BakeSize(maxTexture, index, normal, diffuse);
        int pixels = size.W * size.H;
        if (pixels == 0) size = (1, 1);
        pixels = size.W * size.H;
        var id = index != null ? Fit(index, size, ResampleFilter.Nearest) : null;
        var nrm = normal != null ? Fit(normal, size, ResampleFilter.Auto) : null;
        var dif = diffuse != null ? Fit(diffuse, size, ResampleFilter.Auto) : null;

        bool textured = id != null || nrm != null || dif != null;

        // Dye (SampledRows models the _id read only, so a legacy material on its normal-alpha fallback is never dyed). A
        // textured material sampling channel-0/1 dyeable rows carries SOLONA_dye masks, within the dye budget, and bakes
        // undyed; otherwise a dyeable material whose undyed colours are pure white gets the default dye on channel 0.
        var dyeRows = legacy && id == null ? null : GearMaterialWriter.ReadDyeRows(mtrl);
        var sampled = dyeRows != null ? GlbDye.SampledRows(id, pixels) : null;
        var channels = budget.Dye && textured && dyeRows != null ? GlbDye.Channels(dyeRows, sampled!) : [];
        long dyeTexels = (long)pixels * (channels.Count == 2 ? 3 : 2);
        var dyeMask = channels.Count > 0 && budget.TakeDyeTexels(GlbBakeBudget.ChargeKey(mtrl), dyeTexels, item)
            ? new GlbDyeMask(pixels) : null;
        if (dyeMask == null && dyeRows != null && GlbDye.ShouldDye(table, dyeRows, sampled!, paths.Diffuse != null))
            table = GlbDye.Apply(table, dyeRows);
        int? DyeChannel(int row) => row < dyeRows!.Length ? GlbDye.DyedChannel(dyeRows[row]) : null;

        var baseLinear = new Vector3[pixels];
        var emissive = new Vector3[pixels];
        var rough = new float[pixels];
        var metal = new float[pixels];
        for (int p = 0; p < pixels; p++)
        {
            int pair; float w; int weightA;
            if (legacy && id == null) { pair = nrm != null ? ContentIndexTexture.RowOf(nrm[p * 4 + 3]) : 1; w = 1f; weightA = 255; }
            else if (id != null) { pair = ContentIndexTexture.RowOf(id[p * 4]); weightA = id[p * 4 + 1]; w = weightA / 255f; }
            else { pair = 1; w = 1f; weightA = 255; }
            int rowA = (pair - 1) * 2;
            var a = table[rowA];
            var b = table[rowA + 1];
            dyeMask?.Add(p, a, b, w, weightA, DyeChannel(rowA), DyeChannel(rowA + 1), dif);
            var colour = NonNegativeFinite(Vector3.Lerp(b.Diffuse, a.Diffuse, w));
            if (dif != null) colour *= new Vector3(ToLinear(dif[p * 4]), ToLinear(dif[p * 4 + 1]), ToLinear(dif[p * 4 + 2]));
            baseLinear[p] = colour;
            emissive[p] = emissiveOn ? NonNegativeFinite(Vector3.Lerp(b.Emissive, a.Emissive, w)) : Vector3.Zero;
            if (legacy)
            {
                float ra = a.Field3 > 0f ? CharacterShaderUpgrade.RoughnessFromShininess(a.Field3) : 1f;
                float rb = b.Field3 > 0f ? CharacterShaderUpgrade.RoughnessFromShininess(b.Field3) : 1f;
                rough[p] = Unit(rb + (ra - rb) * w);
                metal[p] = 0f;
            }
            else
            {
                rough[p] = Unit(b.Roughness + (a.Roughness - b.Roughness) * w);
                metal[p] = Unit(b.Metalness + (a.Metalness - b.Metalness) * w);
            }
        }

        // Base colour (sRGB) with the normal's blue as alpha (divided, for a blending character/characterlegacy material).
        byte[]? basePng = null;
        GlbDyeMaps? dyeMaps = null;
        var baseFactor = Vector4.One;
        if (textured)
        {
            var rgba = new byte[pixels * 4];
            for (int p = 0; p < pixels; p++)
            {
                rgba[p * 4] = ToSrgb8(baseLinear[p].X); rgba[p * 4 + 1] = ToSrgb8(baseLinear[p].Y); rgba[p * 4 + 2] = ToSrgb8(baseLinear[p].Z);
                rgba[p * 4 + 3] = alpha == GlbAlpha.Opaque || nrm == null ? (byte)255 : Opacity(nrm[p * 4 + 2], divide);
            }
            // A divisor exists only where AlphaMode saw a normal map, so normal is set here.
            if (divide is { } dv1 && alpha == GlbAlpha.Blend && !Sheer(normal!, dv1)) (alpha, cutoff) = (GlbAlpha.Mask, 0.5f);
            basePng = Png(rgba, size);
            if (dyeMask != null)
            {
                dyeMask.SetAlpha(rgba);
                dyeMaps = dyeMask.Encode(size, alpha == GlbAlpha.Opaque, channels, GlbBakeBudget.ChargeKey(mtrl), dyeTexels);
            }
        }
        else baseFactor = new Vector4(Unit(baseLinear[0].X), Unit(baseLinear[0].Y), Unit(baseLinear[0].Z), 1f);

        // Metallic-roughness (linear): a texture only where the sampled rows differ.
        byte[]? mrPng = null;
        float metallicFactor = metal[0], roughnessFactor = rough[0];
        if (textured && (!AllSame(rough) || !AllSame(metal)))
        {
            var rgba = new byte[pixels * 4];
            for (int p = 0; p < pixels; p++)
            {
                rgba[p * 4] = 255; rgba[p * 4 + 1] = Byte8(rough[p]); rgba[p * 4 + 2] = Byte8(metal[p]); rgba[p * 4 + 3] = 255;
            }
            mrPng = Png(rgba, size);
            metallicFactor = roughnessFactor = 1f;
        }

        // Emissive: the rows' glow over its peak (sRGB map), the peak above 1 as KHR_materials_emissive_strength.
        float peak = 0f;
        foreach (var e in emissive) peak = MathF.Max(peak, MathF.Max(e.X, MathF.Max(e.Y, e.Z)));
        byte[]? emissivePng = null;
        var emissiveFactor = Vector3.Zero;
        float strength = 1f;
        if (peak > 1e-4f)
        {
            float scale = peak > 1f ? peak : 1f;
            strength = scale;
            if (textured && !AllSame(emissive))
            {
                var rgba = new byte[pixels * 4];
                for (int p = 0; p < pixels; p++)
                {
                    var e = emissive[p] / scale;
                    rgba[p * 4] = ToSrgb8(e.X); rgba[p * 4 + 1] = ToSrgb8(e.Y); rgba[p * 4 + 2] = ToSrgb8(e.Z); rgba[p * 4 + 3] = 255;
                }
                emissivePng = Png(rgba, size);
                emissiveFactor = Vector3.One;
            }
            else emissiveFactor = Vector3.Clamp(emissive[0] / scale, Vector3.Zero, Vector3.One);
        }

        return new BakedMaterial(GlbMaterialKind.Baked, basePng, baseFactor, mrPng, metallicFactor, roughnessFactor,
                                 nrm != null ? Png(NormalMap(nrm), size) : null,
                                 emissivePng, emissiveFactor, strength, alpha, cutoff, doubleSided, dyeMaps);
    }

    /// <summary>
    /// Whether a .tex holds its whole first mip for the formats the decoder reads, so a file shorter than its header says
    /// falls back instead of decoding as zeros. An unknown format is left to the decoder.
    /// </summary>
    internal static bool HoldsFirstMip(byte[] tex, int w, int h)
    {
        long at = BitConverter.ToUInt32(tex, 28);
        if (at < 80) at = 80;
        return at + TextureLoader.Mip0ByteSize(BitConverter.ToUInt32(tex, 4), w, h) <= tex.Length;
    }

    /// <summary>
    /// alphaMode from <c>g_AlphaThreshold</c> (t), the transparency flag (F) and the shader. Rule D6 (plan glb-export),
    /// after character.shpk's alpha-test discard ("discards where normal BLUE × vertex alpha is below it",
    /// <see cref="MatcapMaterial.ConstAlphaThreshold"/>): t in (0,1) → MASK at t; t ≥ 1 with F → BLEND; t ≥ 1 without F →
    /// MASK just under 1; t 0, absent or non-finite → OPAQUE, or with F a MASK cutting only fully clear texels. Without a
    /// normal map there is nothing to cut by: OPAQUE.
    /// <para/>
    /// A character.shpk or characterlegacy.shpk material with F and a finite t &gt; 0 blends instead (#158,
    /// glb-legacy-sheer): the game's blending pixel shaders (both disassembled, g_AlphaThreshold =
    /// g_MaterialParameter[0].w, the same divide and alpha-test families in each) write opacity
    /// <c>t &gt; 0 ? saturate(a / t) : a</c> with a = normal blue × vertex alpha, discarding only near-zero dissolve texels.
    /// That mapping from F was inferred from Fireworks' own screenshot (sheer sleeves), not from the shader's selector
    /// tables, and only those two shaders were measured, so characterscroll, characterglass and the rest keep D6. The
    /// returned divisor is t: the base alpha is <see cref="Opacity"/> of the resampled blue. Such a BLEND whose divided alpha
    /// has no <see cref="Sheer"/> region is demoted to MASK at 0.5 after the bake: a cut looks the same there, and glTF
    /// viewers neither write depth for BLEND nor sort within a mesh. D6's own BLEND on other shaders is left as it was.
    /// </summary>
    internal static (GlbAlpha Mode, float Cutoff, float? Divide) AlphaMode(string shader, bool hasNormal, float? threshold,
                                                                         bool transparency)
    {
        if (!hasNormal) return (GlbAlpha.Opaque, 0.5f, null);
        float t = threshold is { } v && float.IsFinite(v) ? v : 0f;
        if (shader is Character or Legacy && transparency && t > 0f) return (GlbAlpha.Blend, 0.5f, t);
        if (t > 0f && t < 1f) return (GlbAlpha.Mask, t, null);
        if (t >= 1f) return transparency ? (GlbAlpha.Blend, 0.5f, null) : (GlbAlpha.Mask, MathF.Min(t, 1f) - 1f / 512f, null);
        return transparency ? (GlbAlpha.Mask, 0.004f, null) : (GlbAlpha.Opaque, 0.5f, null);
    }

    /// <summary>
    /// One texel's opacity: the blue itself without a divisor, else saturate(blue / divide), saturated explicitly so a
    /// tiny or subnormal divisor gives 255, never the 0 a non-finite quotient would round to.
    /// </summary>
    internal static byte Opacity(byte blue, float? divide)
    {
        if (divide is not { } t) return blue;
        if (blue == 0) return 0;
        float q = blue / 255f / t;
        return !(q < 1f) ? (byte)255 : (byte)MathF.Round(q * 255f);
    }

    /// <summary>Divided alpha above this is drawn; between it and 255 minus it, in between (neither clear nor solid).</summary>
    internal const int SheerBand = 13;

    /// <summary>The percentage of drawn texels that must sit in a sheer region for a material to stay BLEND.</summary>
    internal const int SheerShare = 2;

    /// <summary>A sheer texel's whole (2r+1)² neighbourhood is in between: 5×5, so soft cut edges don't count.</summary>
    internal const int SheerRadius = 2;

    /// <summary>
    /// Whether the normal's divided opacity, at the normal's own resolution (so neither <c>--max-texture</c> nor the
    /// bake size changes the answer), has a real sheer region: at least <see cref="SheerShare"/>% of its drawn texels
    /// (opacity above <see cref="SheerBand"/>) are in between with their whole <see cref="SheerRadius"/> neighbourhood
    /// in between too, a neighbour past the image's edge counting as its nearest edge texel. Soft or resampled cut edges
    /// and fine dithered mesh have almost none (measured: solid garments 0–0.6%, Amidala's sleeves 4.6%, Fireworks 57%).
    /// </summary>
    private static bool Sheer(Texture normal, float divide)
    {
        var (sheer, drawn) = SheerCounts(normal.Rgba, normal.Width, normal.Height, divide);
        return SheerEnough(sheer, drawn);
    }

    /// <summary>At least <see cref="SheerShare"/>% of the drawn texels are sheer; nothing drawn is never sheer.</summary>
    internal static bool SheerEnough(long sheer, long drawn) => drawn > 0 && sheer * 100L >= drawn * SheerShare;

    /// <summary>The <see cref="Sheer"/> measurement of an RGBA normal: its sheer and drawn texel counts.</summary>
    internal static (long Sheer, long Drawn) SheerCounts(byte[] rgba, int w, int h, float divide)
    {
        int r = SheerRadius;
        var lut = new byte[256];
        for (int b = 0; b < 256; b++) lut[b] = Opacity((byte)b, divide);
        var mid = new bool[w * h];
        long drawn = 0;
        for (int p = 0; p < w * h; p++)
        {
            byte a = lut[rgba[p * 4 + 2]];
            if (a > SheerBand) drawn++;
            mid[p] = a > SheerBand && a < 255 - SheerBand;
        }
        if (drawn == 0) return (0, 0);
        // Rows first: a texel whose 2r+1 horizontal neighbours (clamped) are all in between; then the same down columns.
        var row = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool all = true;
                for (int dx = -r; dx <= r && all; dx++) all = mid[y * w + Math.Clamp(x + dx, 0, w - 1)];
                row[y * w + x] = all;
            }
        long sheer = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!row[y * w + x]) continue;
                bool all = true;
                for (int dy = -r; dy <= r && all; dy++) all = row[Math.Clamp(y + dy, 0, h - 1) * w + x];
                if (all) sheer++;
            }
        return (sheer, drawn);
    }

    /// <summary>glTF normal: the <c>_n</c> red and green (green flipped per <see cref="FlipNormalGreen"/>), Z rebuilt.</summary>
    private static byte[] NormalMap(byte[] n)
    {
        var r = new byte[n.Length];
        for (int p = 0; p < n.Length; p += 4)
        {
            byte g = FlipNormalGreen ? (byte)(255 - n[p + 1]) : n[p + 1];
            float x = n[p] / 255f * 2f - 1f, y = g / 255f * 2f - 1f;
            float z = MathF.Sqrt(MathF.Max(0f, 1f - x * x - y * y));
            r[p] = n[p]; r[p + 1] = g; r[p + 2] = Byte8(z * 0.5f + 0.5f); r[p + 3] = 255;
        }
        return r;
    }

    /// <summary>The largest source texture's size, its longer side brought down to the cap, aspect kept, never scaled up.</summary>
    private static (int W, int H) BakeSize(int maxTexture, params Texture?[] sources)
    {
        var big = sources.Where(t => t != null).OrderByDescending(t => (long)t!.Width * t.Height).FirstOrDefault();
        if (big == null) return (0, 0);
        int side = Math.Max(big.Width, big.Height);
        if (side <= maxTexture) return (big.Width, big.Height);
        double s = (double)maxTexture / side;
        return (Math.Max(1, (int)Math.Round(big.Width * s)), Math.Max(1, (int)Math.Round(big.Height * s)));
    }

    private static byte[] Fit(Texture t, (int W, int H) size, ResampleFilter filter)
        => t.Width == size.W && t.Height == size.H ? t.Rgba
         : TextureLoader.Resample(t.Rgba, t.Width, t.Height, size.W, size.H, filter);

    internal static byte[] Png(byte[] pixels, (int W, int H) size,
                               StbImageWriteSharp.ColorComponents components = StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha)
    {
        using var mem = new MemoryStream();
        new StbImageWriteSharp.ImageWriter().WritePng(pixels, size.W, size.H, components, mem);
        return mem.ToArray();
    }

    private static readonly float[] SrgbToLinear = Enumerable.Range(0, 256).Select(i => Linear((byte)i)).ToArray();

    internal static float ToLinear(byte v) => SrgbToLinear[v];

    internal static byte ToSrgb8(float linear)
    {
        float c = Unit(linear);
        float s = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return Byte8(s);
    }

    internal static byte Byte8(float v) => (byte)MathF.Round(Unit(v) * 255f);

    private static float Unit(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;

    internal static Vector3 NonNegativeFinite(Vector3 v)
        => new(float.IsFinite(v.X) ? MathF.Max(v.X, 0f) : 0f, float.IsFinite(v.Y) ? MathF.Max(v.Y, 0f) : 0f,
               float.IsFinite(v.Z) ? MathF.Max(v.Z, 0f) : 0f);

    private static bool AllSame(float[] a) => a.All(x => x == a[0]);

    private static bool AllSame(Vector3[] a) => a.All(x => x == a[0]);
}
