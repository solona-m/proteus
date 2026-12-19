using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The Studio's wiring of a garment kept on the body it was made for (source text: the panel is ImGui and has no seam):
/// Preview is held only through <c>StudioPartBodies.HeldPart</c>, while a skin check is pending, or for a refused pair;
/// the skin checks run only in that shape, off the framework thread, and only <c>KeptOnOwnSkin.Claim</c>.
/// </summary>
public class KeptOnOwnBodyPanelTests
{
    private static string Repo([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    /// <summary>A Gui file's code, its doc comments taken out (they name members in <c>see</c> tags).</summary>
    private static string Gui(string file)
        => Regex.Replace(File.ReadAllText(Path.Combine(Repo(), "Proteus", "Gui", file)).Replace("\r\n", "\n"), @"^\s*///.*\n", "",
                         RegexOptions.Multiline);

    private static readonly string Panel = Gui("BodyRetargetPanel.cs");
    private static readonly string PartBodies = Gui("BodyRetargetPanel.PartBodies.cs");

    /// <summary>The body of the first method whose signature contains <paramref name="signature"/>, braces matched.</summary>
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

    private static int At(string body, string what)
    {
        int at = body.IndexOf(what, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {what}");
        return at;
    }

    private const string KeptGuard = "if (!string.Equals(SourceDir, bodyDir, StringComparison.OrdinalIgnoreCase)";

    private static string DrawActions => Method(Panel, "private void DrawActions(");
    private static string EnsureSkinClaims => Method(PartBodies, "private void EnsureSkinClaims(");
    private static string KeptOnOwnWhy => Method(PartBodies, "private KeptOnOwnHold KeptOnOwnWhy(");

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-12")]
    [Trait("Plan", "EDGE-keep-own-body-21")]
    [Trait("Plan", "EDGE-keep-own-body-23")]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void Preview_holds_only_through_StudioPartBodies()
    {
        string actions = DrawActions;
        // A check started this frame is busy this frame.
        Assert.True(At(actions, "EnsureSkinClaims(") < At(actions, "bool busy"));
        string busy = actions[At(actions, "bool busy")..actions.IndexOf(';', At(actions, "bool busy"))];
        Assert.Contains("claimCache.AnyPending", busy);
        Assert.Contains("RetargetInputs.Ready(inputs, from, targetHasEnd, refused || hold.Checking || hold.Why != null)", actions);

        string why = KeptOnOwnWhy;
        Assert.True(At(why, "EnsureSkinClaims(") < At(why, "StudioPartBodies.HeldPart("));
        Assert.True(At(why, "return KeptOnOwnHold.Pending") < At(why, "string.Format("));
        Assert.Contains("RetargetInputs.EffectiveReplaceSkin(replaceSkin, CrossSexEnd(ctx))", why);
        Assert.Matches(new Regex(@"NeedsNewSkin\s*\?\s*string\.Format\(Strings\.Parts\.RetargetPartBodyNeedsSkinFmt,[^;]*Strings\.Parts\.RetargetReplaceSkin\)"), why);
        Assert.Matches(new Regex(@":\s*string\.Format\(Strings\.Parts\.RetargetPartBodyNotYetFmt,"), why);
        // A failed check holds with the localized note; its raw reason (English, maybe a local path) only goes to the log.
        Assert.Matches(new Regex(@"if \(answer\.Value\.Error != null\)\s*return new KeptOnOwnHold\(false, part\.Slot, string\.Format\(Strings\.Parts\.RetargetPartBodyNotYetFmt,"), why);
        Assert.DoesNotContain("RetargetRefusedFmt", why);

        // The skin checks run in EnsureSkinClaims only, off this thread, and call nothing of KeptOnOwnSkin but Claim.
        string ensure = EnsureSkinClaims;
        string run = ensure[At(ensure, "Task.Run(")..];
        Assert.Contains("KeptOnOwnSkin.Claim(", run);
        // The made-for files are read inside the task, never on this thread.
        Assert.Equal(2, Regex.Matches(run, @"File\.ReadAllBytes\(").Count);
        Assert.DoesNotContain("File.Read", ensure[..At(ensure, "Task.Run(")]);
        Assert.Single(Regex.Matches(ensure, @"KeptOnOwnSkin\.\w+"));
        Assert.DoesNotContain("KeptOnOwnSkin.", PartBodies.Replace(ensure, ""));
        Assert.DoesNotContain("KeptOnOwnSkin.", Panel);
        string validate = Method(Panel, "private void StartValidate(");
        Assert.DoesNotContain("Claim(", validate);
        Assert.DoesNotContain("SpannedSlots", validate);

        // The note under the parts: only under the part held, and only once it is known to hold.
        Assert.Contains("if (keptOnOwn is { Why: { } keptWhy, Slot: { } keptSlot } && keptSlot == slot)", Panel);
        Assert.DoesNotContain("KeptOnOwnBody(", Panel + PartBodies);
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "AC-keep-own-body-7")]
    [Trait("Plan", "EDGE-keep-own-body-14")]
    public void Claims_run_only_when_the_garment_stays_on_its_own_body()
    {
        string ensure = EnsureSkinClaims;
        int guard = At(ensure, KeptGuard);
        // Past the guard it returns, having dropped every old check: no key and no task before it.
        Assert.True(guard < At(ensure, "KeptOnOwnClaimCache.ClaimKey("));
        Assert.True(guard < At(ensure, "Task.Run("));
        string refused = ensure[guard..At(ensure, "return;")];
        Assert.Contains("claimCache.Need([])", refused);
        // That return is the guard's own: the block the guard opens is still open at it.
        Assert.True(refused.Count(c => c == '{') - refused.Count(c => c == '}') == 1, $"the guard's block closes before its return: {refused}");
        Assert.Single(Regex.Matches(ensure, @"ClaimKey\("));
        // Keyed by the garment's bytes as the Studio holds them, in both places a key is made.
        Assert.Equal(2, Regex.Matches(PartBodies, @"ClaimKey\(garmentKey, garmentBytes, bodyDir, ").Count);
        Assert.Equal(2, Regex.Matches(PartBodies, @"byte\[\] garmentBytes = ctx\.GarmentBytes;").Count);
        Assert.Single(Regex.Matches(ensure, @"Task\.Run\("));

        string why = KeptOnOwnWhy;
        int whyGuard = At(why, KeptGuard);
        Assert.True(whyGuard < At(why, "return KeptOnOwnHold.Pending"));
        Assert.True(whyGuard < At(why, "answer.Value.Error"));
        Assert.True(whyGuard < At(why, "EnsureSkinClaims("));
        // Exactly the one condition, so nothing more can let a garment kept on its body skip the checks.
        Assert.Contains(KeptGuard + ") return KeptOnOwnHold.None;", why);
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-27")]
    public void A_refused_pair_holds_preview_whatever_the_kept_on_own_hold()
    {
        Assert.Contains("refused || hold.Checking || hold.Why != null", DrawActions);
        Assert.Contains("refusals[key] = StudioYas.RefusalText(", Panel);
        Assert.DoesNotContain("refusals", KeptOnOwnWhy);
        Assert.DoesNotContain("refusals", EnsureSkinClaims);
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-9")]
    [Trait("Plan", "EDGE-keep-own-body-15")]
    public void StartPlan_logs_dropped_extras_only_for_a_garment_kept_on_its_own_body_with_a_part_moved()
    {
        string plan = Method(Panel, "private void StartPlan(");
        string moved = plan[At(plan, "var keptMoved")..At(plan, "string keptBodyName")];
        Assert.Contains("string.Equals(SourceDir, mainDir, StringComparison.OrdinalIgnoreCase)", moved);
        Assert.Contains(": []", moved);
        Assert.Contains("keptMoved.Count > 0", plan);
        Assert.True(At(plan, "keptMoved.Count > 0") < At(plan, "StudioPartBodies.ExtrasDroppedNote("));
    }
}
