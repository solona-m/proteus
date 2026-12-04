using System;

namespace Proteus.Refit.Glb;

/// <summary>
/// The pack can't be shown: <c>--glb</c> exits 2 printing <c>{"why":"<see cref="Kind"/>"}</c>. The kind is always one of
/// the constants below, never text from the pack or a path, because solona.art reads it.
/// </summary>
internal sealed class GlbRefusal(string kind) : Exception(kind)
{
    public const string Usage = "usage";
    public const string NotAPack = "not-a-pack";
    public const string NoGarment = "no-garment";
    public const string RaceNotCovered = "race-not-covered";
    public const string NoGeometry = "no-geometry";

    public string Kind { get; } = kind;
}

/// <summary>
/// Every bound the exporter keeps on a stranger's pack. <see cref="Default"/> is what the command runs with; tests lower
/// one limit at a time (and can make a model, a material or the scene writer throw) through <c>GlbCommand.Run</c>.
/// </summary>
internal sealed record GlbLimits
{
    public static readonly GlbLimits Default = new();

    /// <summary>Most bytes inflated from the archive in one run, every entry together; past it entries read as unreadable.</summary>
    public long MaxInflatedBytes { get; init; } = 1L << 30;

    /// <summary>Most garment models shown; the rest (in sorted order) are left out.</summary>
    public int MaxModels { get; init; } = 64;

    /// <summary>Most distinct material names read from one model; its further materials are left out.</summary>
    public int MaxMaterialsPerModel { get; init; } = 128;

    /// <summary>Most material variant folders scored for one item (the lowest, plus the IMC entry's folder).</summary>
    public int MaxVariantCandidates { get; init; } = 32;

    /// <summary>Most entries an archive may list.</summary>
    public int MaxEntries { get; init; } = 65_536;

    /// <summary>Most bytes one manifest (meta.json, default_mod.json, a group file) may inflate to.</summary>
    public long MaxManifestBytes { get; init; } = 16L << 20;

    /// <summary>Most bytes all the manifests together may inflate to; past it the pack is refused.</summary>
    public long MaxManifestTotalBytes { get; init; } = 64L << 20;

    /// <summary>Most v3 group files a pack may carry; past it the pack is refused.</summary>
    public int MaxGroupFiles { get; init; } = 1024;

    /// <summary>Most bytes any other entry may inflate to; past it the entry counts as unreadable.</summary>
    public long MaxEntryBytes { get; init; } = 256L << 20;

    /// <summary>Most distinct materials baked; the rest get the flat fallback.</summary>
    public int MaxMaterials { get; init; } = 64;

    /// <summary>Most texture pixels decoded in one run; past it the remaining materials get the flat fallback.</summary>
    public long MaxDecodedPixels { get; init; } = 256L * 1024 * 1024;

    /// <summary>
    /// Most decoded dye-picture texels one model may carry (rest + mask, plus the base of a two-channel material), charged
    /// once per (distinct material content, gear item) (KAN-42). Must equal solona-art's <c>DYE_TEXELS</c> (scripts/models.py, static/js/site.js;
    /// ADR 0004): past it the site refuses the whole file, so materials past it here export without dye instead.
    /// </summary>
    public long MaxDyeTexels { get; init; } = 4L * 2048 * 2048;

    /// <summary>Largest side a .tex header may declare and still be decoded.</summary>
    public int MaxTextureSide { get; init; } = 4096;

    /// <summary>Test seam: store every attribute as float32 and every index as uint32 (no KHR_mesh_quantization), through
    /// the same grouping, order and chunking, so tests can compare the quantized export against it.</summary>
    public bool FloatGeometry { get; init; }

    /// <summary>Test seam: thrown while one model is read (by sorted index), to prove containment.</summary>
    public Func<int, Exception?>? ModelFault { get; init; }

    /// <summary>Test seam: thrown while one material is baked (by game path).</summary>
    public Func<string, Exception?>? MaterialFault { get; init; }

    /// <summary>Test seam: thrown once the scene is assembled, before the file is written.</summary>
    public Func<Exception?>? SceneFault { get; init; }

    /// <summary>Test seam: a game-data read the baker makes on purpose, to prove the guard.</summary>
    public bool TouchGameData { get; init; }

    /// <summary>Test seam: counts the bytes each texture header peek read.</summary>
    public Action<string, long>? HeaderPeek { get; init; }

    /// <summary>Test seam: counts the bytes read from each capped entry.</summary>
    public Action<string, long>? BytesRead { get; init; }

    /// <summary>Test seam: lets a scene of mannequin skin alone be written, so the genital rule can be checked on a real
    /// pack whose defaults hide its garment.</summary>
    public bool AllowSkinOnlyScene { get; init; }

    /// <summary>Test seam: switches the genital rule off, to compare garment triangle counts with it on.</summary>
    public bool SkipGenitalRule { get; init; }

    /// <summary>The entry-list and manifest bounds, as <see cref="PackArchive"/> takes them.</summary>
    public PackReadLimits PackRead => new()
    {
        MaxEntries = MaxEntries, MaxManifestBytes = MaxManifestBytes, MaxManifestTotalBytes = MaxManifestTotalBytes,
        MaxGroupFiles = MaxGroupFiles, BytesRead = BytesRead,
    };
}
