using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services.Matcap;

/// <summary>
/// A square bit-packed mask at a texture sheet's resolution (plan overlay-row-matcap, D5): one bit per texel, row-major.
/// 2 MB at 4096², where a byte mask would be 16 MB.
/// </summary>
public sealed class BitMask
{
    private readonly ulong[] bits;

    public BitMask(int size)
    {
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        bits = new ulong[((long)size * size + 63) / 64];
    }

    private BitMask(int size, ulong[] bits) { Size = size; this.bits = bits; }

    /// <summary>The side, in texels.</summary>
    public int Size { get; }

    /// <summary>Bytes held, for the verdict cache's budget.</summary>
    public long Bytes => bits.LongLength * 8;

    public bool this[int i]
    {
        get => (bits[i >> 6] & (1ul << (i & 63))) != 0;
        set
        {
            if (value) bits[i >> 6] |= 1ul << (i & 63);
            else bits[i >> 6] &= ~(1ul << (i & 63));
        }
    }

    /// <summary>The texel at (<paramref name="x"/>, <paramref name="y"/>), wrapped onto the sheet.</summary>
    public bool At(int x, int y)
    {
        int wx = ((x % Size) + Size) % Size, wy = ((y % Size) + Size) % Size;
        return this[wy * Size + wx];
    }

    /// <summary>Set the texel at (<paramref name="x"/>, <paramref name="y"/>), wrapped onto the sheet.</summary>
    public void SetAt(int x, int y)
    {
        int wx = ((x % Size) + Size) % Size, wy = ((y % Size) + Size) % Size;
        this[wy * Size + wx] = true;
    }

    public int Count()
    {
        int n = 0;
        foreach (var w in bits) n += System.Numerics.BitOperations.PopCount(w);
        return n;
    }

    public bool IsEmpty() => Array.TrueForAll(bits, w => w == 0);

    public BitMask Clone() => new(Size, (ulong[])bits.Clone());

    /// <summary>This |= <paramref name="other"/> (same size).</summary>
    public void Or(BitMask other)
    {
        if (other.Size != Size) throw new ArgumentException("mask sizes differ");
        for (int i = 0; i < bits.Length; i++) bits[i] |= other.bits[i];
    }

    /// <summary>This &amp;= ~<paramref name="other"/> (same size).</summary>
    public void AndNot(BitMask other)
    {
        if (other.Size != Size) throw new ArgumentException("mask sizes differ");
        for (int i = 0; i < bits.Length; i++) bits[i] &= ~other.bits[i];
    }

    /// <summary>A 64-bit content hash (size included), for keys: never the array itself.</summary>
    public ulong Hash()
    {
        ulong h = 0xCBF29CE484222325ul ^ (ulong)Size;
        foreach (var w in bits)
        {
            h ^= w;
            h *= 0x100000001B3ul;
            h ^= h >> 29;
        }
        return h;
    }
}

/// <summary>The one matcap an overlay's row list carries (plan D11): the first by row, A before B.</summary>
/// <param name="Row">1-based row pair.</param>
/// <param name="IsA">Sub-row A (else B).</param>
/// <param name="Image">The bare image file name, as stored.</param>
/// <param name="Extra">How many more sub-rows named a matcap and were ignored.</param>
/// <param name="Print">The chosen cell composites as a print (<see cref="RowBlend"/> other than Paint).</param>
public sealed record ShellMatcapPick(int Row, bool IsA, string Image, int Extra = 0, bool Print = false)
{
    public string Sub => IsA ? "A" : "B";
}

/// <summary>Why a row matcap did or did not draw (the Contract's status codes).</summary>
public static class ShellMatcapStatus
{
    public const string Drawn = "drawn";
    public const string NoRoom = "no-room";
    public const string ImageMissing = "image-missing";
    public const string ImageNameInvalid = "image-name-invalid";
    public const string ImageUnreadable = "image-unreadable";
    public const string ImageNotSquare = "image-not-square";
    public const string ImageTooLarge = "image-too-large";
    public const string NoTemplate = "no-template";
    public const string RowEmpty = "row-empty";
    public const string NothingDrawable = "nothing-drawable";
    public const string UvUnsafe = "uv-unsafe";
    public const string NotCloth = "not-cloth";
    public const string PrintRow = "print-row";
    public const string Failed = "failed";

    // Editor-only: an overlay that never becomes a character.shpk shell.
    public const string NeedsCloth = "needs-cloth";
    public const string PrintOnly = "print-only";
    public const string NoShellSurface = "no-shell-surface";

    /// <summary>Every status, composite and editor-only, for the localisation check.</summary>
    public static readonly string[] All =
    [
        Drawn, NoRoom, ImageMissing, ImageNameInvalid, ImageUnreadable, ImageNotSquare, ImageTooLarge, NoTemplate,
        RowEmpty, NothingDrawable, UvUnsafe, NotCloth, PrintRow, Failed, NeedsCloth, PrintOnly, NoShellSurface,
    ];
}

/// <summary>What became of one overlay layer's row matcap in the last composite (plan D13).</summary>
public sealed record ShellMatcapOutcome(string ModDirectory, string? Group, string? Option, int Row, string Sub,
                                        string Image, string Status, int RowTexels = 0, int CutTexels = 0,
                                        int Triangles = 0);

/// <summary>
/// One host's answer for a companion layer (plan D4 d, D20): the texels its kept triangles cover, the texels a rejected
/// row triangle or a cap covers, and whether its UVs could be judged at all.
/// </summary>
public sealed record MatcapFootprint(BitMask? Allowed, BitMask? Denied, int Size, int Kept, int Rejected, bool Unsafe);

/// <summary>
/// Matcaps on one colour-set row of a Proteus overlay shell (plan overlay-row-matcap): the pure rules. A sub-row names an
/// image; the composite draws a companion shell on the game's matcap shader beneath the overlay's shell and opens the
/// overlay's alpha gate (normal blue) on that row only where the companion lies beneath. No I/O here.
/// </summary>
public static class ShellMatcap
{
    /// <summary>The longest image name a sub-row may carry.</summary>
    public const int MaxNameLength = 128;

    /// <summary>The image types an overlay matcap takes: the ones whose size can be read before decoding (D7).</summary>
    public static readonly string[] Extensions = [".png", ".dds", ".tex"];

    /// <summary>The cut's margin in sheet texels: one for the bilinear sample, four for a BC7 block (D15).</summary>
    public const int CutMargin = 1 + 4;

    /// <summary>Alpha at or above which a row texel counts as the row (below it, it is see-through: sheer).</summary>
    public const byte RowAlpha = 128;

    /// <summary>
    /// A name safe to look up in a folder listing: bare (no separator, drive, NUL, dot-segment), not rooted, at most
    /// <see cref="MaxNameLength"/> characters, and one of <see cref="Extensions"/>. Names come from third-party metadata.
    /// </summary>
    public static bool ValidName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength) return false;
        if (name.IndexOfAny(['/', '\\', ':', '\0']) >= 0) return false;
        if (name is "." or ".." || name.StartsWith("..", StringComparison.Ordinal)) return false;
        if (Path.IsPathRooted(name)) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (!string.Equals(name, name.Trim(), StringComparison.Ordinal)) return false;
        var ext = Path.GetExtension(name);
        return Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The matcap this row list carries: the first sub-row naming one, by row ascending then A before B (D11). Null when
    /// none does. Rows outside 1–16 are ignored.
    /// </summary>
    public static ShellMatcapPick? Pick(IEnumerable<ColorTableRowPreset>? rows)
    {
        if (rows == null) return null;
        ShellMatcapPick? first = null;
        int extra = 0;
        foreach (var r in rows.Where(r => r.Row is >= 1 and <= 16).OrderBy(r => r.Row))
        {
            foreach (var (cell, isA) in new[] { (r.SubRowA, true), (r.SubRowB, false) })
            {
                if (cell?.Matcap is not { } name || string.IsNullOrEmpty(name)) continue;
                if (first == null) first = new ShellMatcapPick(r.Row, isA, name, Print: cell.Blend != RowBlend.Paint);
                else extra++;
            }
        }
        return first == null ? null : first with { Extra = extra };
    }

    /// <summary>
    /// A cell holding nothing but a matcap (D18): a matcap, Paint, no print target, and every other field blank. Such a
    /// cell is invisible to every colour and mode rule.
    /// </summary>
    public static bool IsMatcapOnly(ColorTableSubRowPreset? cell)
        => cell is { Matcap: { Length: > 0 } }
        && cell.Blend == RowBlend.Paint && cell.PrintOnto == null
        && ContentGlowRow.IsBlank(cell, ignoreMatcap: true);

    /// <summary>
    /// The rows every colour consumer reads (D18): matcap-only cells removed, and a row left with no cell removed. The
    /// same list (not a copy) when nothing had to go, so a mod without a matcap is untouched.
    /// </summary>
    public static List<ColorTableRowPreset>? ColourRows(List<ColorTableRowPreset>? rows)
    {
        if (rows == null || !rows.Any(r => IsMatcapOnly(r.SubRowA) || IsMatcapOnly(r.SubRowB))) return rows;
        var result = new List<ColorTableRowPreset>(rows.Count);
        foreach (var r in rows)
        {
            var a = IsMatcapOnly(r.SubRowA) ? null : r.SubRowA;
            var b = IsMatcapOnly(r.SubRowB) ? null : r.SubRowB;
            if (a == null && b == null && (r.SubRowA != null || r.SubRowB != null)) continue;
            result.Add(new ColorTableRowPreset { Row = r.Row, SubRowA = a, SubRowB = b });
        }
        return result;
    }

    /// <summary>
    /// One matcap per colour set (D11): every sub-row other than (<paramref name="row"/>, <paramref name="isA"/>) loses its
    /// matcap, and a cell left blank is dropped (a row left with no cell too). Returns the sub-row it was moved from, or
    /// null when no other sub-row had one.
    /// </summary>
    public static (int Row, bool IsA)? KeepOne(List<ColorTableRowPreset> rows, int row, bool isA)
    {
        (int, bool)? moved = null;
        foreach (var r in rows.ToList())
        {
            if (r.SubRowA is { Matcap: not null } a && !(r.Row == row && isA))
            {
                moved ??= (r.Row, true);
                a.Matcap = null;
                if (ContentGlowRow.IsBlank(a) && a.Blend == RowBlend.Paint && a.PrintOnto == null) r.SubRowA = null;
            }
            if (r.SubRowB is { Matcap: not null } b && !(r.Row == row && !isA))
            {
                moved ??= (r.Row, false);
                b.Matcap = null;
                if (ContentGlowRow.IsBlank(b) && b.Blend == RowBlend.Paint && b.PrintOnto == null) r.SubRowB = null;
            }
            if (r.SubRowA == null && r.SubRowB == null) rows.Remove(r);
        }
        return moved;
    }

    /// <summary>
    /// Whether a shell on <paramref name="d"/> can carry the matcap <paramref name="pick"/> names: null when it can, else
    /// the status that says why not. A mask shell is never asked (D12); callers skip it before this.
    /// </summary>
    public static string? Applies(OverlayDescriptor d, ShellMatcapPick pick)
    {
        if (d.IsMaskShell) return ShellMatcapStatus.NotCloth;
        var shader = d.ShaderPackage;
        if (string.Equals(shader, RenderModeInference.GlowShader, StringComparison.OrdinalIgnoreCase))
            return ShellMatcapStatus.NotCloth;
        if (string.Equals(shader, OverlayDescriptor.SkinShader, StringComparison.OrdinalIgnoreCase))
            return ShellMatcapStatus.NeedsCloth;
        if (!string.Equals(shader, OverlayDescriptor.DefaultGearShader, StringComparison.OrdinalIgnoreCase))
            return ShellMatcapStatus.NotCloth;
        if (pick.Print) return ShellMatcapStatus.PrintRow;
        return null;
    }

    /// <summary>
    /// The row and see-through masks of one shell sheet (D4, D5), at the sheet's own size <paramref name="size"/>.
    /// <paramref name="alpha"/> is the shell's final coverage (after row opacity); <paramref name="index"/> the UNREPAIRED
    /// row selector (RGBA, red = row pair, green &gt; 127 = sub-row A), null meaning row 16 A everywhere. A Row texel is on
    /// the row with alpha ≥ <see cref="RowAlpha"/>; a SeeThrough texel is off the row and less than opaque, on the row and
    /// below <see cref="RowAlpha"/>, or inside the toe-cap region.
    /// </summary>
    public static (BitMask Row, BitMask SeeThrough, BitMask? ToeRegion, int RowTexels) Masks(
        byte[] alpha, byte[]? index, int size, int row, bool isA, byte[]? toeCap = null, int toeCapSize = 0)
    {
        int n = size * size;
        if (alpha.Length < n) throw new ArgumentException("alpha smaller than the sheet");
        var rowMask = new BitMask(size);
        var see = new BitMask(size);
        BitMask? toe = toeCap != null && toeCapSize > 0 && toeCap.Length >= toeCapSize * toeCapSize ? new BitMask(size) : null;
        int rowTexels = 0;
        for (int y = 0; y < size; y++)
        {
            int ty = toe != null ? (int)((long)y * toeCapSize / size) : 0;
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                bool onRow;
                if (index != null && index.Length >= n * 4)
                {
                    int pair = ContentIndexTexture.OverlayRowOf(index[i * 4]);
                    bool a = index[i * 4 + 1] > 127;
                    onRow = pair == row && a == isA;
                }
                else onRow = row == 16 && isA;

                byte al = alpha[i];
                bool inToe = false;
                if (toe != null)
                {
                    int tx = (int)((long)x * toeCapSize / size);
                    inToe = toeCap![ty * toeCapSize + tx] > 0;
                    if (inToe) toe[i] = true;
                }
                if (onRow && al >= RowAlpha && !inToe) { rowMask[i] = true; rowTexels++; }
                if ((!onRow && al < 255) || (onRow && al < RowAlpha) || inToe) see[i] = true;
            }
        }
        return (rowMask, see, toe, rowTexels);
    }

    /// <summary>The companion's normal (D2): the shell's relief kept in red/green, blue and alpha full.</summary>
    public static byte[] CompanionNormal(byte[] norm)
    {
        var c = (byte[])norm.Clone();
        for (int i = 0; i + 3 < c.Length; i += 4) { c[i + 2] = 255; c[i + 3] = 255; }
        return c;
    }

    /// <summary>
    /// Open the shell's alpha gate on its matcap row (D15): blue 0 on every Row texel whose whole window of
    /// ±<see cref="CutMargin"/> texels lies in <paramref name="footprint"/>. Off the sheet counts as outside, so the cut is
    /// conservative at the edges. Returns how many texels were cut; a footprint of another size cuts nothing.
    /// </summary>
    public static int ApplyCut(byte[] norm, int size, BitMask row, BitMask? footprint)
    {
        if (footprint == null || footprint.Size != size || row.Size != size || norm.Length < size * size * 4) return 0;
        // Summed-area table of the footprint, (size+1)² ints.
        int s1 = size + 1;
        var sat = new int[(long)s1 * s1];
        for (int y = 0; y < size; y++)
        {
            int run = 0;
            for (int x = 0; x < size; x++)
            {
                if (footprint[y * size + x]) run++;
                sat[(y + 1) * s1 + x + 1] = sat[y * s1 + x + 1] + run;
            }
        }
        int m = CutMargin, full = (2 * m + 1) * (2 * m + 1), cut = 0;
        for (int y = m; y < size - m; y++)
            for (int x = m; x < size - m; x++)
            {
                int i = y * size + x;
                if (!row[i]) continue;
                int x0 = x - m, y0 = y - m, x1 = x + m + 1, y1 = y + m + 1;
                int sum = sat[y1 * s1 + x1] - sat[y0 * s1 + x1] - sat[y1 * s1 + x0] + sat[y0 * s1 + x0];
                if (sum != full) continue;
                norm[i * 4 + 2] = 0;
                cut++;
            }
        return cut;
    }

    /// <summary>
    /// Footprints of every host drawing one material, combined (D20): (∪ Allowed) ∧ ¬(∪ Denied). Null — no cut — when
    /// any member is unsafe, when sizes disagree, or when nothing is allowed.
    /// </summary>
    public static BitMask? CombineFootprints(IEnumerable<MatcapFootprint> footprints)
    {
        BitMask? allowed = null, denied = null;
        int size = 0;
        foreach (var f in footprints)
        {
            if (f.Unsafe) return null;
            if (size == 0) size = f.Size;
            else if (f.Size != size) return null;
            if (f.Allowed != null)
            {
                if (f.Allowed.Size != size) return null;
                if (allowed == null) allowed = f.Allowed.Clone(); else allowed.Or(f.Allowed);
            }
            if (f.Denied != null)
            {
                if (f.Denied.Size != size) return null;
                if (denied == null) denied = f.Denied.Clone(); else denied.Or(f.Denied);
            }
        }
        if (allowed == null) return null;
        if (denied != null) allowed.AndNot(denied);
        return allowed.IsEmpty() ? null : allowed;
    }

    /// <summary>
    /// The companion layer beneath <paramref name="main"/> (D2, D4): its own material, no coverage, no cap, no reinforced
    /// toe, the main's push scale and geometry strengths, and the masks the writer judges its triangles by.
    /// </summary>
    public static SecondSkinLayer CompanionLayerFor(SecondSkinLayer main, string material, BitMask row, BitMask seeThrough,
                                                    BitMask? toeRegion) => new()
    {
        MaterialName = material,
        PushScale = main.PushScale,
        BustBridgeStrength = main.BustBridgeStrength,
        NippleSmoothStrength = main.NippleSmoothStrength,
        CleftBridgeStrength = main.CleftBridgeStrength,
        NavelBridgeStrength = main.NavelBridgeStrength,
        FoldSmoothStrength = main.FoldSmoothStrength,
        MatcapFor = main.MaterialName,
        MatcapRow = row,
        MatcapSeeThrough = seeThrough,
        MatcapToeRegion = toeRegion,
    };
}

/// <summary>
/// The companion verdict cache (D19): a host whose companion came out empty or unsafe, remembered with that host's Denied
/// mask so the next identical composite neither stages the companion nor runs the writer twice. An LRU bounded by bytes
/// and entries.
/// </summary>
public sealed class CompanionVerdictCache
{
    public const long MaxBytes = 32L * 1024 * 1024;
    public const int MaxEntries = 64;

    /// <param name="Status"><see cref="ShellMatcapStatus.NothingDrawable"/> or <see cref="ShellMatcapStatus.UvUnsafe"/>.</param>
    /// <param name="Denied">The host's Denied mask; null for an unsafe host.</param>
    public sealed record Verdict(string Status, BitMask? Denied, int Size, int Rejected);

    private readonly LinkedList<(string Key, Verdict Value)> order = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, Verdict Value)>> map = new(StringComparer.Ordinal);
    private long bytes;
    private readonly object gate = new();

    public int Count { get { lock (gate) return map.Count; } }
    public long HeldBytes { get { lock (gate) return bytes; } }

    public bool TryGet(string key, out Verdict verdict)
    {
        lock (gate)
        {
            if (map.TryGetValue(key, out var node))
            {
                order.Remove(node);
                order.AddFirst(node);
                verdict = node.Value.Value;
                return true;
            }
        }
        verdict = null!;
        return false;
    }

    public void Put(string key, Verdict verdict)
    {
        lock (gate)
        {
            if (map.TryGetValue(key, out var had))
            {
                bytes -= had.Value.Value.Denied?.Bytes ?? 0;
                order.Remove(had);
                map.Remove(key);
            }
            var node = order.AddFirst((key, verdict));
            map[key] = node;
            bytes += verdict.Denied?.Bytes ?? 0;
            while (order.Count > 0 && (bytes > MaxBytes || map.Count > MaxEntries))
            {
                var last = order.Last!;
                order.RemoveLast();
                map.Remove(last.Value.Key);
                bytes -= last.Value.Value.Denied?.Bytes ?? 0;
            }
        }
    }

    public void Clear()
    {
        lock (gate) { order.Clear(); map.Clear(); bytes = 0; }
    }

    /// <summary>
    /// The verdict key (D19): the host's geometry inputs with the companion left out, the authored caps, the masks, the
    /// sheet and the host's identity.
    /// </summary>
    public static string Key(string? hostGeometryKey, ulong authoredCapsHash, ulong rowHash, ulong seeThroughHash,
                             int sheet, string hostIdentity)
        => $"{hostIdentity}\n{sheet}\n{rowHash:x16}\n{seeThroughHash:x16}\n{authoredCapsHash:x16}\n{hostGeometryKey ?? "-"}";
}
