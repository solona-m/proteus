using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Proteus.Services;

namespace Proteus.Refit.Glb;

/// <summary>
/// <c>--glb &lt;pack.pmp&gt; --out &lt;file.glb&gt; [--race cNNNN] [--max-texture N] [--no-dye]</c>: one Penumbra pack
/// as one self-contained binary glTF for solona.art's 3D viewer — the garment its default options show, in bind pose, in
/// its undyed in-game colours, with <c>SOLONA_dye</c> masks for the site's dye picker (solona-art ADR 0004), built from
/// the pack's own files alone, each entry tagged with the gear item that drew it (KAN-42). A dyeable material without
/// masks (<c>--no-dye</c>, or refused by the dye budget when it is baked) keeps the default dye on pure white; a further
/// gear item refused for an already-masked bake shows that bake undyed, with no entry. The budget is charged per
/// (material, gear item), so the stderr count is of those pairs.
/// <para/>
/// Exit 0: written, nothing on stdout; stderr says how many dyeable materials were left out over the dye budget, if any.
/// Exit 2: refused, one line <c>{"why":"&lt;kind&gt;"}</c> on stdout (the usage
/// line itself is written by <c>Program.Dispatch</c>, the one place a usage error lands). Exit 1: anything else,
/// including any attempt to read game data. A refusal or error never touches an existing <c>--out</c>.
/// </summary>
internal static class GlbCommand
{
    public static int Run(Dictionary<string, string> opts, TextWriter stdout, TextWriter stderr, GlbLimits? limits = null)
    {
        limits ??= GlbLimits.Default;
        string pack = Value(opts, "glb");
        string output = Value(opts, "out");
        foreach (var key in opts.Keys)
            if (key is not ("glb" or "out" or "race" or "max-texture" or "no-dye"))
                throw new Program.UsageException($"--{key} is not a --glb option.");

        string? race = null;
        if (opts.TryGetValue("race", out var r))
        {
            if (r.Length != 5 || (r[0] != 'c' && r[0] != 'C') || !r[1..].All(char.IsAsciiDigit) || ModelRace.Index(r) == null
                || r[3..] != "01")
                throw new Program.UsageException("--race wants c and four digits naming a playable race (c0201).");
            race = "c" + r[1..];
        }
        int maxTexture = 2048;
        if (opts.TryGetValue("max-texture", out var mt)
            && (!int.TryParse(mt, NumberStyles.None, CultureInfo.InvariantCulture, out maxTexture) || maxTexture is < 1 or > 8192))
            throw new Program.UsageException("--max-texture wants a whole number from 1 to 8192.");
        if (string.Equals(Path.GetFullPath(pack), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            throw new Program.UsageException("--out must not be the pack itself.");

        try
        {
            var (data, recorder) = ThrowingDataManager.Create();
            var loader = new TextureLoader(data, DispatchProxyLog());
            byte[] glb;
            int dyeLeftOut;
            using (var view = GlbPackView.Open(pack, race, limits))
                glb = GlbSceneWriter.Build(view, loader, data, maxTexture, limits, !opts.ContainsKey("no-dye"), out dyeLeftOut);
            if (recorder.Calls > 0)
            {
                stderr.WriteLine("error: the export asked for game data; nothing was written.");
                return 1;
            }
            var dir = Path.GetDirectoryName(Path.GetFullPath(output));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            PenumbraModMeta.AtomicWrite(output, glb);
            if (dyeLeftOut > 0)
                stderr.WriteLine(DyeLeftOutLine(dyeLeftOut));
            return 0;
        }
        catch (GlbRefusal refusal)
        {
            stdout.Write(JsonSerializer.Serialize(new { why = refusal.Kind }) + "\n");
            stderr.WriteLine("refused: " + refusal.Kind);
            return 2;
        }
        catch (Exception ex) when (ex is not Program.UsageException)
        {
            stderr.WriteLine(Sanitize(ex.ToString()));
            return 1;
        }
    }

    /// <summary>The stderr note for dyeable materials left out over the dye budget: a count, never text from the pack.</summary>
    internal static string DyeLeftOutLine(int n)
        => $"dye: {n} dyeable material(s) left out over the dye budget; export with a smaller --max-texture to keep them";

    /// <summary>The usage line <c>Program.Dispatch</c> prints for a usage error in <c>--glb</c> mode.</summary>
    internal static string UsageLine => JsonSerializer.Serialize(new { why = GlbRefusal.Usage }) + "\n";

    private static string Value(Dictionary<string, string> opts, string key)
        => opts.TryGetValue(key, out var v) && v.Length > 0 ? v : throw new Program.UsageException($"--{key} is required.");

    /// <summary>
    /// Control and format characters (but newlines) replaced: C0/C1 controls, bidi overrides, line and paragraph
    /// separators. Pack-derived text in an exception can neither drive a terminal nor reorder what it shows.
    /// </summary>
    internal static string Sanitize(string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            bool unsafeChar = c != '\n' && (char.IsControl(c) || cat is UnicodeCategory.Format
                                             or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
            sb.Append(unsafeChar ? '?' : c);
        }
        return sb.ToString();
    }

    private static Dalamud.Plugin.Services.IPluginLog DispatchProxyLog()
        => System.Reflection.DispatchProxy.Create<Dalamud.Plugin.Services.IPluginLog, SilentLog>();
}
