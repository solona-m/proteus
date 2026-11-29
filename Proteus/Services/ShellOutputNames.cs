using System;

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
    /// anything else.
    /// </summary>
    public static bool TryShellStem(string leaf, out string stem) => TryShellSlot(leaf, out stem, out _);

    /// <summary>
    /// <see cref="TryShellStem"/>, plus the texture slot (<c>norm</c>, <c>id</c>, …) for a texture leaf; empty for
    /// a material.
    /// </summary>
    public static bool TryShellSlot(string leaf, out string stem, out string slot)
    {
        stem = ""; slot = "";
        if (string.IsNullOrEmpty(leaf) || leaf.Length < 4 || !leaf.StartsWith("ss_", StringComparison.OrdinalIgnoreCase))
            return false;

        bool material;
        if (leaf.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)) material = true;
        else if (leaf.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) material = false;
        else return false;

        var body = leaf[..leaf.LastIndexOf('.')];
        // "ss_" + one letter, then nothing or "_…".
        if (body.Length < 4 || !char.IsLetterOrDigit(body[3])) return false;
        if (body.Length > 4 && body[4] != '_') return false;
        var rest = body.Length > 4 ? body[5..] : "";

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
            slot = rest;
        }

        // Lower case: disk letters are 0-9a-z, and a stem is a lookup key.
        stem = "ss_" + char.ToLowerInvariant(body[3]);
        return true;
    }

    /// <summary>The shell stem of <paramref name="leaf"/>, or the leaf unchanged when it is not a shell output.</summary>
    public static string ShellKeyOf(string leaf) => TryShellStem(leaf, out var stem) ? stem : leaf;

    private static bool IsHash(string s)
    {
        if (s.Length != HashHexLength) return false;
        foreach (var c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }
}
