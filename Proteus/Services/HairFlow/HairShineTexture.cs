using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Proteus.Services.HairFlow;

/// <summary>
/// Makes a hair's mask texture glossier. In hair.shpk the mask's green is how rough the hair is and its red, squared, how
/// strong the highlight; no material constant reaches either, so the texture has to change. Always from the author's file:
/// applied to its own result it would stack.
/// <para/>
/// The file keeps its header, offsets and length, at every mip level: a malformed .tex crashes the game.
/// </summary>
internal static class HairShineTexture
{
    /// <summary>The block codec: decode whole 4×4 blocks to RGBA (null when it can't), and encode RGBA as BC7.</summary>
    internal sealed record Codec(Func<uint, byte[], int, int, byte[]?> Decode, Func<byte[], int, int, byte[]> EncodeBc7);

    /// <summary>The plugin's own codec: a level is decoded as a texture of one level.</summary>
    internal static Codec CodecOf(TextureLoader loader) => new(
        (format, blocks, width, height) =>
        {
            var tex = new byte[HeaderSize + blocks.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(tex, Texture2D);
            BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(4), format);
            BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(8), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(10), (ushort)height);
            BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(12), 1);
            tex[14] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(28), HeaderSize);
            blocks.CopyTo(tex, HeaderSize);
            return loader.LoadTexBytesAsRgba(tex, "a hair mask's mip level")?.rgba;
        },
        (rgba, width, height) => loader.EncodeBlockCompressed(rgba, width, height, TexEncoding.Bc7));

    internal enum Refusal { None, NotATexture, UnsupportedFormat, TooLarge, Damaged }

    /// <param name="Bytes">The new file; null when refused.</param>
    /// <param name="Levels">How many mip levels changed.</param>
    /// <param name="LevelsInFile">How many the header lists.</param>
    internal readonly record struct Result(byte[]? Bytes, int Levels, int LevelsInFile, Refusal Refused);

    private const uint Bgra8 = 0x1450, Bgrx8 = 0x1451, Bc3 = 0x3431, Bc7 = 0x6432;
    internal const int HeaderSize = 80;
    private const int MaxLevels = 13, MaxSide = 8192;
    private const uint Texture2D = 0x00800000;

    /// <summary>Green is not lowered past this: a mirror-smooth strand glitters instead of shining.</summary>
    private const int RoughnessFloor = 20;

    /// <summary>How much of the curve 100% uses. All of it turned the highlight on dark hair nearly white in game.</summary>
    private const float Strongest = 0.45f;

    private readonly record struct Level(int Offset, int Size, int Width, int Height);

    internal static bool IsCompressed(uint format) => format is Bc3 or Bc7;

    /// <summary>The red and green every author value becomes at <paramref name="percent"/>; the same values at 0.</summary>
    internal static (byte[] Red, byte[] Green) Curve(int percent)
    {
        float f = Strongest * Math.Clamp(percent, 0, 100) / 100f;
        byte[] red = new byte[256], green = new byte[256];
        for (int v = 0; v < 256; v++)
        {
            green[v] = (byte)MathF.Round(MathF.Max(Math.Min(v, RoughnessFloor), v * (1f - 0.6f * f)));
            // The second curve lifts the middle without clipping the top; the first keeps what the author left dull dull.
            red[v] = (byte)MathF.Round(MathF.Min(v * (1f + 2f * f), 255f * MathF.Pow(v / 255f, 1f - 0.7f * f)));
        }
        return (red, green);
    }

    /// <summary>The author's mask at <paramref name="percent"/> shine.</summary>
    internal static Result Apply(byte[] original, int percent, Codec codec)
    {
        var (levels, listed, refused) = Levels(original, original.Length);
        if (refused != Refusal.None) return new Result(null, 0, listed, refused);
        if (percent <= 0) return new Result((byte[])original.Clone(), 0, listed, Refusal.None);

        uint format = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(4));
        var (red, green) = Curve(percent);
        var bytes = (byte[])original.Clone();
        foreach (var level in levels)
        {
            if (!IsCompressed(format))
            {
                for (int p = level.Offset; p < level.Offset + level.Size; p += 4)
                {
                    bytes[p + 1] = green[bytes[p + 1]];
                    bytes[p + 2] = red[bytes[p + 2]];
                }
                continue;
            }
            // Whole blocks: what lies past a small level's edge is encoded with it, so it must be decoded with it too.
            int width = (level.Width + 3) / 4 * 4, height = (level.Height + 3) / 4 * 4;
            var rgba = codec.Decode(format, original.AsSpan(level.Offset, level.Size).ToArray(), width, height);
            if (rgba == null || rgba.Length != width * height * 4) return new Result(null, 0, listed, Refusal.Damaged);
            for (int p = 0; p < rgba.Length; p += 4)
            {
                rgba[p] = red[rgba[p]];
                rgba[p + 1] = green[rgba[p + 1]];
            }
            var blocks = codec.EncodeBc7(rgba, width, height);
            if (blocks.Length != level.Size) return new Result(null, 0, listed, Refusal.Damaged);
            blocks.CopyTo(bytes, level.Offset);
        }
        // Both take 16 bytes a block, so only the format's code differs.
        if (format == Bc3) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), Bc7);
        return new Result(bytes, levels.Count, listed, Refusal.None);
    }

    /// <summary>Why a mask can't take shine, and how many pixels it holds, read from its header and length alone.</summary>
    /// <param name="head">The file's first <see cref="HeaderSize"/> bytes.</param>
    internal static (Refusal Refused, bool Compressed, long Pixels) Check(ReadOnlySpan<byte> head, long length)
    {
        var (levels, _, refused) = Levels(head, length);
        if (refused != Refusal.None) return (refused, false, 0);
        long pixels = 0;
        foreach (var level in levels) pixels += (long)level.Width * level.Height;
        return (Refusal.None, IsCompressed(BinaryPrimitives.ReadUInt32LittleEndian(head[4..])), pixels);
    }

    /// <summary>
    /// Where the mip levels are. Some tools write the offsets an uncompressed texture would have, pointing past the end of
    /// the file, over levels that are all there one after another: those are found by their packed place instead.
    /// </summary>
    private static (List<Level> Levels, int Listed, Refusal Refused) Levels(ReadOnlySpan<byte> tex, long length)
    {
        if (tex.Length < HeaderSize || length < HeaderSize) return ([], 0, Refusal.NotATexture);
        uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(tex), format = BinaryPrimitives.ReadUInt32LittleEndian(tex[4..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(tex[8..]), height = BinaryPrimitives.ReadUInt16LittleEndian(tex[10..]);
        int depth = BinaryPrimitives.ReadUInt16LittleEndian(tex[12..]), listed = Math.Max(1, tex[14] & 0x7F);
        if ((attributes & Texture2D) == 0 || depth > 1 || tex[15] > 1 || width == 0 || height == 0 || listed > MaxLevels)
            return ([], listed, Refusal.NotATexture);
        if (format is not (Bgra8 or Bgrx8 or Bc3 or Bc7)) return ([], listed, Refusal.UnsupportedFormat);
        if (width > MaxSide || height > MaxSide) return ([], listed, Refusal.TooLarge);

        List<Level> stored = [], packed = [];
        long next = 0;
        bool packing = true;
        for (int i = 0; i < listed; i++)
        {
            int w = Math.Max(1, width >> i), h = Math.Max(1, height >> i);
            int size = (int)TextureLoader.Mip0ByteSize(format, w, h);
            long at = BinaryPrimitives.ReadUInt32LittleEndian(tex[(28 + i * 4)..]);
            bool sound = at >= HeaderSize && at + size <= length && (stored.Count == 0 || at >= stored[^1].Offset + stored[^1].Size);
            if (i == 0)
            {
                if (!sound) return ([], listed, Refusal.Damaged);
                next = at;
            }
            if (sound) stored.Add(new Level((int)at, size, w, h));
            packing &= next + size <= length;
            if (packing) packed.Add(new Level((int)next, size, w, h));
            next += size;
        }
        var levels = stored.Count == listed || packed.Count < 2 ? stored : packed;
        // A level left as BC3 under a BC7 header would read as noise.
        return format == Bc3 && levels.Count < listed ? ([], listed, Refusal.Damaged) : (levels, listed, Refusal.None);
    }
}
