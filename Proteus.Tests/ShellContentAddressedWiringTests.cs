using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Content-addressed shell output's wiring (the a0053/ril shell drawn on the a0081/nek host, 2026-11-29), pinned by
/// reading the source: CompositorService and the shell build cannot run in a test. Textual and deliberately so: change
/// these with the code.
/// </summary>
public class ShellContentAddressedWiringTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    private static string Source(string relative) => File.ReadAllText(Path.Combine(Root(), "Proteus", relative));

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    private static void Before(string body, string first, string then)
    {
        int a = body.IndexOf(first, StringComparison.Ordinal), b = body.IndexOf(then, StringComparison.Ordinal);
        Assert.True(a >= 0, $"no {first}");
        Assert.True(b >= 0, $"no {then}");
        Assert.True(a < b, $"{first} must come before {then}");
    }

    private static string SecondSkin => Source("Services/SecondSkinService.cs");

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-1")]
    public void PublishModel_names_the_model_by_content()
    {
        // [AC-shell-content-addressed-1]
        var publish = Method(Source("Services/SecondSkinService.HostModelBuild.cs"), "private void PublishModel()");
        Assert.Contains("ShellOutputNames.Model(h, ShellOutputNames.ContentHash(shell))", publish);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "Proteus"), "*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("$\"secondskin_{h}.mdl\"", File.ReadAllText(f));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-2")]
    public void No_positional_shell_names_are_built_outside_ShellOutputNames()
    {
        // [AC-shell-content-addressed-2] Disk names only; game paths (".../texture/ss_{letter}_") are untouched.
        var positional = new Regex(@"\$""(ss_\{[^}]+\}\.mtrl|ss_\{[^}]+\}_\{[^}]+\}\.tex|ct_\{[^}]+\}_\{[^}]+\}\.tex|effect_\{[^}]+\}\.avfx|secondskin_\{[^}]+\}\.mdl)""");
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "Proteus", "Services"), "*.cs"))
        {
            if (Path.GetFileName(f) == "ShellOutputNames.cs") continue;
            var hit = positional.Match(File.ReadAllText(f));
            Assert.False(hit.Success, $"{Path.GetFileName(f)} builds a positional name: {hit.Value}");
        }
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-2")]
    [Trait("Plan", "EDGE-shell-content-addressed-23")]
    public void WriteShellSlot_names_from_its_skip_hash_and_skips_existing()
    {
        // [AC-shell-content-addressed-2] [EDGE-shell-content-addressed-23]
        var slot = Method(SecondSkin, "private WriteOutcome WriteShellSlot(");
        Before(slot, "var hash = content", "disk = Path.Combine(texturesDir, ShellOutputNames.Texture(letter, slot, hash));");
        Before(slot, "ShellOutputNames.Texture(letter, slot, hash)", "if (!File.Exists(disk))");
        Assert.DoesNotContain("_texHashes", slot);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-7")]
    public void WriteDeferredNormals_names_through_WriteShellSlot()
    {
        // [EDGE-shell-content-addressed-7]
        var deferred = Method(SecondSkin, "internal void WriteDeferredNormals(");
        Assert.Contains("WriteShellSlot(\"norm\", norm, pn.Size, pn.Size, pn.TexturesDir, pn.Letter, compress,", deferred);
        Assert.DoesNotContain("Hash(norm)", deferred);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-8")]
    public void Deferred_normal_failure_still_falls_back_to_LastNormalFor()
    {
        // [EDGE-shell-content-addressed-8]
        var deferred = Method(SecondSkin, "internal void WriteDeferredNormals(");
        Assert.Contains("LastNormalFor(pn.TexturesDir, pn.Letter, except: disk)", deferred);
        Before(deferred, "if (outcome == WriteOutcome.OutputWriteFailed) onOutputWriteFailed?.Invoke();", "LastNormalFor(");
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-6")]
    public void Materials_are_named_by_their_own_bytes()
    {
        // [EDGE-shell-content-addressed-6]
        const string named = "ShellOutputNames.Material(diskChar, ShellOutputNames.ContentHash(mtrl))";
        Assert.Contains(named, Method(Source("Services/SecondSkinService.ShellTextureBake.cs"), "private void AssignSlots()"));
        Assert.Contains(named, Source("Services/SecondSkinService.ShellSetBuild.cs"));
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "Proteus"), "*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("DependencyHash", File.ReadAllText(f));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-3")]
    public void ApplyShells_ors_the_diff_into_the_redraw_decision()
    {
        // [AC-shell-content-addressed-3]
        var apply = Method(Source("Services/CompositorService.ShellPhase.cs"), "private void ApplyShells(");
        Assert.Contains("ShellRedirectDiff.Compare(run.compositor._lastShellRedirects, shells.Redirects)", apply);
        Assert.Contains("bool modelChanged = shells.ModelChanged || diff.ModelChanged;", apply);
        Assert.Contains("bool shellChanged = shells.ShellChanged || diff.AnyChanged;", apply);
        Assert.Contains("bool nothingChanged = !modelChanged && !shapesChanged && !hostsChanged", apply);
        Assert.Contains("run.nextNeedFullRedraw = modelChanged || shapesChanged || hostsChanged", apply);
        Assert.Contains("run.nextShellRedirects = new Dictionary<string, string>(shells.Redirects", apply);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-4")]
    [Trait("Plan", "EDGE-shell-content-addressed-20")]
    public void Last_shell_map_is_committed_only_at_publish()
    {
        // [AC-shell-content-addressed-4] [EDGE-shell-content-addressed-20]
        var commit = Method(Source("Services/CompositorService.CompositeRun.cs"), "private bool CommitLocators()");
        Before(commit, "if (compositor.Superseded(epoch))",
               "compositor._lastShellRedirects = nextShellRedirects ?? new(StringComparer.OrdinalIgnoreCase);");
        Assert.DoesNotContain("_lastShellRedirects =", Source("Services/CompositorService.ShellPhase.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-21")]
    public void Last_shell_map_cleared_on_no_shell_and_no_mods()
    {
        // [EDGE-shell-content-addressed-21] The empty-entries early return clears it; with no shell built
        // nextShellRedirects is null (reset at the start of the shell phase), so the commit stores an empty map.
        var run = Source("Services/CompositorService.CompositeRun.cs");
        var early = run[run.IndexOf("if (entries.Count == 0)", StringComparison.Ordinal)..];
        Before(early, "compositor._lastShellRedirects = new(StringComparer.OrdinalIgnoreCase);", "compositor.ClearShellLocators();");
        Assert.Contains("run.nextShellRedirects = null;", Source("Services/CompositorService.ShellPhase.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-24")]
    public void Disable_clears_the_last_shell_map_and_hosts()
    {
        // [EDGE-shell-content-addressed-24]
        var overrides = Source("Services/CompositorService.Overrides.cs");
        Before(overrides, "WriteManagedModJson(new Dictionary<string, string>());",
               "_lastShellRedirects = new(StringComparer.OrdinalIgnoreCase);");
        Before(overrides, "WriteManagedModJson(new Dictionary<string, string>());",
               "_lastShellHostPaths = new(StringComparer.OrdinalIgnoreCase);");
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-5")]
    public void Prune_logs_its_report()
    {
        // [AC-shell-content-addressed-5]
        var prune = Method(Source("Services/CompositorService.Publish.cs"), "private void PruneManagedOutput(");
        Assert.Contains("ManagedOutputPrune.Run(managedModDir, keep, DateTime.UtcNow,", prune);
        Assert.Contains("Volatile.Read(ref _compositesInFlight) <= 1 && !Superseded(epoch)", prune);
        Assert.Contains("compositor.PruneSupersededOutput(epoch);", Source("Services/CompositorService.CompositeRun.cs"));
        Assert.Contains("report.FilesLeft", prune);
        Assert.Contains("report.BytesLeft", prune);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-6")]
    [Trait("Plan", "EDGE-shell-content-addressed-14")]
    public void Highlighter_and_light_lookup_match_by_stem()
    {
        // [AC-shell-content-addressed-6] [EDGE-shell-content-addressed-14]
        var hl = Source("Interop/ColorTableHighlighter.cs");
        Assert.Contains("ShellOutputNames.ShellKeyOf(leaf)", hl);
        Assert.Contains("foreach (var leaf in leaves) set.Add(Key(leaf));", Method(hl, "private static HashSet<string> ToSet("));
        Assert.Contains("!ShellOutputNames.SameKeys(cur.Leaves, materialLeaves)", Method(hl, "public void SetPreview("));
        Assert.Contains("targetLeaves.Contains(Key(m.Leaf))", Method(hl, "private void Apply("));
        Assert.Contains("_appliedLeaves.Contains(Key(leaf))", hl);
        Assert.Contains("ShellOutputNames.SameKeys(p.Leaves, materialLeaves)", Method(hl, "public bool IsTarget("));

        // Expression-bodied: read from the signature to the end of its statement.
        var comp = Source("Services/CompositorService.cs");
        var sig = comp.IndexOf("public ShellLightProfile? GetShellLight(", StringComparison.Ordinal);
        Assert.True(sig >= 0);
        Assert.Contains("ShellOutputNames.ShellKeyOf(materialLeaf)", comp[sig..comp.IndexOf(';', sig)]);
        Assert.Contains("build.shellLight[$\"ss_{diskChar}\"] = lightProfile;", Source("Services/SecondSkinService.ShellTextureBake.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-7")]
    public void Effect_and_pack_copies_use_content_names()
    {
        // [AC-shell-content-addressed-7]
        Assert.Contains("ShellOutputNames.Effect(host.Slot, ShellOutputNames.ContentHash(bytes))",
                        Source("Services/SecondSkinService.EffectPlacement.cs"));
        var set = Source("Services/SecondSkinService.ShellSetBuild.cs");
        Assert.Contains("RepublishPackTexture(unit.Entry.ModRoot, texGamePath, srcDisk, dstStem, out dstDisk)", set);
        Assert.Contains("redirects[texGamePath] = Rel(outputRoot, dstDisk);", set);
        var glow = Method(SecondSkin, "private byte[]? BuildContentGlowMaterial(");
        Assert.Contains("Path.Combine(texturesDir, $\"ss_{letter}_{slot}\"), out var disk)", glow);
        var republish = Method(SecondSkin, "internal bool RepublishPackTexture(");
        Assert.Contains("ShellOutputNames.PackCopy(dstStemPath, PackCopyStamp(", republish);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-7")]
    [Trait("Plan", "EDGE-shell-content-addressed-17")]
    public void Pack_copies_skip_a_stamped_file_that_exists()
    {
        // [AC-shell-content-addressed-7] [EDGE-shell-content-addressed-17] After a restart the memo is empty; the stamped
        // name alone proves the copy, so 290 MB of pack art is never re-read. Every route.
        var republish = Method(SecondSkin, "internal bool RepublishPackTexture(");
        Assert.Contains("return !File.Exists(dstDisk) && CopyPackFile(cached, dstDisk);", republish);
        Assert.Contains("return !File.Exists(dstDisk) && CopyPackFile(srcDisk, dstDisk);", republish);
        var compressed = Method(SecondSkin, "internal bool? RepublishCompressed(");
        Before(compressed, "dstDisk = ShellOutputNames.PackCopy(dstStemPath, PackCopyStamp(srcFile,", "if (File.Exists(dstDisk)) return false;");
        Before(compressed, "if (File.Exists(dstDisk)) return false;", "textureLoader.LoadTexAsRgba(srcFile)");
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-2")]
    public void Texture_names_carry_the_writer_salt()
    {
        // [AC-shell-content-addressed-2] An existing texture is trusted across sessions, so a writer change must rename.
        Assert.Contains("ShellOutputNames.TextureWriterSalt(compress, TextureLoader.NativeEncoderAvailable)",
                        Method(SecondSkin, "private WriteOutcome WriteShellSlot("));
        Assert.Contains("ShellOutputNames.TextureWriterSalt(compressing, TextureLoader.NativeEncoderAvailable)",
                        Method(SecondSkin, "private byte[]? BuildContentGlowMaterial("));
        Assert.Contains("ShellOutputNames.EncoderSalt(TextureLoader.NativeEncoderAvailable)",
                        Method(SecondSkin, "internal bool? RepublishCompressed("));
        Assert.Contains("ShellOutputNames.TextureWriterSalt(compressing: false, nativeEncoder: false)",
                        Method(SecondSkin, "internal static ulong PackCopyStamp("));
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-18")]
    public void Shared_pack_texture_is_still_deduped_by_source()
    {
        // [EDGE-shell-content-addressed-18]
        var set = Source("Services/SecondSkinService.ShellSetBuild.cs");
        Before(set, "if (claimed && string.Equals(from, srcDisk, StringComparison.OrdinalIgnoreCase)) continue;",
               "service.RepublishPackTexture(unit.Entry.ModRoot, texGamePath, srcDisk, dstStem, out dstDisk)");
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-26")]
    public void Glow_publish_keeps_its_own_encoding()
    {
        // [EDGE-shell-content-addressed-26] BC7 for every non-index slot, the flat-normal fallback included.
        var glow = Method(SecondSkin, "private byte[]? BuildContentGlowMaterial(");
        var publish = glow[glow.IndexOf("string? Publish(", StringComparison.Ordinal)..glow.IndexOf("string? Republish(", StringComparison.Ordinal)];
        Assert.Contains("encoding = TexEncoding.Bc7;", publish);
        Assert.DoesNotContain("WriteShellSlot(", publish);
        Assert.DoesNotContain("IsBlueAllWhite(", publish);
        Assert.Contains("ShellOutputNames.Texture(letter, slot, hash)", publish);
    }
}
