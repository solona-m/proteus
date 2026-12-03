using System;
using System.Collections.Generic;

namespace Proteus.Services;

/// <summary>
/// The disk file names every second-skin output is published under, and the parsers that read them back off a live
/// handle. Every name carries a content hash (16 lowercase hex): Penumbra hands the game a model or texture by its
/// disk path, and the game serves a resource it already loaded from that path again, so rewriting a file in place
/// left the OLD shell drawn (the a0053/ril shell on the a0081/nek host, 2026-11-29). A new name per content does not.
/// Game paths never change; only the redirect values do.
/// <para/>
/// Shapes (relative to the managed mod):
/// <list type="bullet">
/// <item><c>models/secondskin_{h}_{hash}.mdl</c></item>
/// <item><c>materials/ss_{letter}_{hash}.mtrl</c></item>
/// <item><c>textures/ss_{letter}_{slot}_{hash}.tex</c> (the normal: <c>ss_{letter}_norm_{hash}.tex</c>)</item>
/// <item><c>textures/ct_{letter}_{n}_{stamp}.tex</c> (a republished pack texture, by source stamp)</item>
/// <item><c>vfx/effect_{slot}_{hash}.avfx</c></item>
/// </list>
/// Every <c>ss_</c> name keeps the letter at index 3 and <c>_</c> at index 4: the live-handle readers
/// (<c>ShellColorsetApplier</c>, <c>ColorTableHighlighter</c>, <c>ShellNormalGhost</c>) key on that.
/// Everything that builds or recognises a shell output name goes through here (normals: <see cref="ShellTextureNames"/>).
/// </summary>
internal static class ShellOutputNames
{
    internal const int HashHexLength = 16;

    /// <summary>The content hash a published name carries.</summary>
    public static ulong ContentHash(byte[] data) => SecondSkinService.SlotHash(data);

    public static string Model(int hostIndex, ulong hash) => $"secondskin_{hostIndex}_{hash:x16}.mdl";

    public static string Material(char letter, ulong hash) => $"ss_{letter}_{hash:x16}.mtrl";

    public static string Texture(char letter, string slot, ulong hash) => $"ss_{letter}_{slot}_{hash:x16}.tex";

    public static string Effect(string slot, ulong hash) => $"effect_{slot}_{hash:x16}.avfx";

    /// <summary>
    /// A republished pack texture: <paramref name="stemPath"/> (a full path without extension, e.g.
    /// <c>…\textures\ct_a_0</c>) with the source stamp appended.
    /// </summary>
    public static string PackCopy(string stemPath, ulong stamp) => $"{stemPath}_{stamp:x16}.tex";

    /// <summary>
    /// The shell stem (<c>ss_{letter}</c>) of a shell material or texture leaf, in any form: <c>ss_X.mtrl</c>,
    /// <c>ss_X_{hex}.mtrl</c>, <c>ss_X_{slot}.tex</c>, <c>ss_X_{slot}_{hex}.tex</c>. Case-insensitive. False for
    /// anything else. Allocation-free (the per-frame light and highlight lookups call it): stems are interned.
    /// </summary>
    public static bool TryShellStem(string leaf, out string stem)
    {
        stem = "";
        if (!Parse(leaf, out char letter, out _, out _)) return false;
        stem = StemOf(letter);
        return true;
    }

    /// <summary>
    /// <see cref="TryShellStem"/>, plus the texture slot (<c>norm</c>, <c>id</c>, …) for a texture leaf; empty for
    /// a material.
    /// </summary>
    public static bool TryShellSlot(string leaf, out string stem, out string slot)
    {
        stem = ""; slot = "";
        if (!Parse(leaf, out char letter, out int slotStart, out int slotLength)) return false;
        stem = StemOf(letter);
        slot = slotLength > 0 ? leaf.Substring(slotStart, slotLength) : "";
        return true;
    }

    /// <summary>The shell stem of <paramref name="leaf"/>, or the leaf unchanged when it is not a shell output.</summary>
    public static string ShellKeyOf(string leaf) => TryShellStem(leaf, out var stem) ? stem : leaf;

    /// <summary>
    /// Whether <paramref name="leaves"/>, taken by <see cref="ShellKeyOf"/>, are exactly the set <paramref name="keys"/>.
    /// Allocation-free, for the editor's per-frame target checks (a handful of leaves).
    /// </summary>
    internal static bool SameKeys(ISet<string> keys, IReadOnlyList<string> leaves)
    {
        int distinct = 0;
        for (int i = 0; i < leaves.Count; i++)
        {
            var k = ShellKeyOf(leaves[i]);
            if (!keys.Contains(k)) return false;
            bool seen = false;
            for (int j = 0; j < i && !seen; j++)
                seen = string.Equals(ShellKeyOf(leaves[j]), k, StringComparison.OrdinalIgnoreCase);
            if (!seen) distinct++;
        }
        return distinct == keys.Count;
    }

    // Interned "ss_0".."ss_z"; a stem is a lookup key, so lower case.
    private static readonly string[] Stems = BuildStems();

    private static string[] BuildStems()
    {
        var s = new string[36];
        for (int i = 0; i < 36; i++) s[i] = "ss_" + (char)(i < 10 ? '0' + i : 'a' + i - 10);
        return s;
    }

    private static string StemOf(char letter)
    {
        char c = char.ToLowerInvariant(letter);
        return c is >= '0' and <= '9' ? Stems[c - '0'] : c is >= 'a' and <= 'z' ? Stems[c - 'a' + 10] : "ss_" + c;
    }

    /// <summary>The grammar behind <see cref="TryShellStem"/>, on spans: the letter, and where the slot sits.</summary>
    private static bool Parse(string leaf, out char letter, out int slotStart, out int slotLength)
    {
        letter = '\0'; slotStart = 0; slotLength = 0;
        if (string.IsNullOrEmpty(leaf) || leaf.Length < 4 || !leaf.StartsWith("ss_", StringComparison.OrdinalIgnoreCase))
            return false;

        bool material;
        if (leaf.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)) material = true;
        else if (leaf.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) material = false;
        else return false;

        var body = leaf.AsSpan(0, leaf.LastIndexOf('.'));
        // "ss_" + one letter, then nothing or "_…".
        if (body.Length < 4 || !char.IsAsciiLetterOrDigit(body[3])) return false;
        if (body.Length > 4 && body[4] != '_') return false;
        var rest = body.Length > 4 ? body[5..] : ReadOnlySpan<char>.Empty;

        if (material)
        {
            if (rest.Length != 0 && !IsHash(rest)) return false;
        }
        else
        {
            if (rest.Length == 0) return false;
            int cut = rest.LastIndexOf('_');
            if (cut > 0 && IsHash(rest[(cut + 1)..])) rest = rest[..cut];
            if (rest.Length == 0 || rest.Contains('_')) return false;
            slotStart = 5;
            slotLength = rest.Length;
        }

        letter = body[3];
        return true;
    }

    private static bool IsHash(ReadOnlySpan<char> s)
    {
        if (s.Length != HashHexLength) return false;
        foreach (var c in s)
            if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    /// <summary>
    /// Bump when a texture writer's output changes for the same input (encoder, mips, header, the index snap): every
    /// shell texture and pack copy is named by its INPUT, and an existing file is trusted across sessions, so only a new
    /// name puts a writer fix on disk. The old files are pruned.
    /// </summary>
    internal const ulong TextureWriterVersion = 1;

    /// <summary>
    /// Folded into every generated or re-encoded texture's name: the writer version and, when compressing, which BC7
    /// encoder ran (native and managed differ byte for byte; the skin compositor salts the same way).
    /// </summary>
    internal static ulong TextureWriterSalt(bool compressing, bool nativeEncoder)
        => (TextureWriterVersion * 0xD6E8FEB86659FD93ul) ^ (compressing ? EncoderSalt(nativeEncoder) : 0ul);

    /// <summary>Which BC7 encoder ran, alone (for a name that carries the writer version already).</summary>
    internal static ulong EncoderSalt(bool nativeEncoder) => nativeEncoder ? 0x9FB21C651E98DF25ul : 0xC13FA9A902A6328Ful;
}
