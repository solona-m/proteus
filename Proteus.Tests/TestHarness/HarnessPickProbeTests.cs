using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Proteus.Gui;
using Proteus.Services;
using Proteus.TestHarness;
using XivLiveMesh;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// <c>GET /studio/pick-probe</c> (plan pick-hidden-parts, AC-7–10): the route over the real server with a scripted
/// Studio, its query parsing, the probe's pure parts, and source checks that it runs the Studio's own paths and writes
/// no frame state.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessPickProbeTests : IDisposable
{
    private readonly HarnessFixture f = new();
    private readonly FakeStudio studio;

    public HarnessPickProbeTests() => studio = f.Game.UseStudio();

    public void Dispose() => f.Dispose();

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    private static Dictionary<string, string> Q(params (string K, string V)[] pairs) => pairs.ToDictionary(p => p.K, p => p.V);

    // ── the route ──

    [Fact, Trait("Plan", "AC-pick-hidden-parts-7")]
    public async Task Probe_route_passes_the_parsed_aim_to_the_studio_and_returns_its_body()
    {
        studio.ProbeBody = new { pick = new { winner = "chara/top.mdl" } };
        var (status, body) = await f.Get("/studio/pick-probe?model=h0181&attribute=atrx_peek_side&index=3");
        Assert.Equal(200, status);
        Assert.Equal("chara/top.mdl", body.GetProperty("pick").GetProperty("winner").GetString());
        var probe = Assert.Single(studio.Probes);
        Assert.Equal(new StudioPickProbeRequest(null, "h0181", "atrx_peek_side", 3), probe);

        Assert.Equal(200, (await f.Get("/studio/pick-probe?x=640&y=360.5")).Status);
        Assert.Equal(new Vector2(640, 360.5f), studio.Probes[1].Screen);
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-8")]
    public async Task Probe_route_needs_no_session_and_records_nothing()
    {
        var before = f.Changes.Leftovers();
        var (_, stateBefore) = await f.Get("/state");
        Assert.True(f.Jobs.TryReserve());
        try
        {
            // Not gated: it answers while a job runs, and no studio-open came first.
            Assert.Equal(200, (await f.Get("/studio/pick-probe?model=top")).Status);
        }
        finally { f.Jobs.Release(); }
        Assert.Equal(before, f.Changes.Leftovers());
        var (_, stateAfter) = await f.Get("/state");
        Assert.Equal(stateBefore.GetProperty("harnessChanges").GetRawText(), stateAfter.GetProperty("harnessChanges").GetRawText());
        Assert.Empty(studio.Opens);
    }

    [Theory, Trait("Plan", "AC-pick-hidden-parts-9")]
    [InlineData(404, "model-not-worn")]
    [InlineData(409, "model-ambiguous")]
    [InlineData(404, "attribute-not-on-model")]
    [InlineData(409, "not-ready")]
    [InlineData(400, "invalid-field")]
    public async Task Probe_refusals_map_to_documented_codes(int status, string code)
    {
        studio.ProbeRefusal = new StudioRefusal(status, code, "refused");
        var (s, body) = await f.Get("/studio/pick-probe?model=top");
        Assert.Equal(status, s);
        Assert.Equal(code, Code(body));
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-9")]
    public async Task No_studio_is_unavailable()
    {
        f.Game.FakeStudio = null;
        var (s, body) = await f.Get("/studio/pick-probe?model=top");
        Assert.Equal(503, s);
        Assert.Equal("studio-unavailable", Code(body));
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-10")]
    public async Task Probe_route_is_listed_and_documented()
    {
        Assert.Contains(("GET", "/studio/pick-probe"), HarnessRouter.Routes);
        var r = await f.Client.PostAsync("/studio/pick-probe", HarnessFixture.Json("{}"));
        Assert.Equal(405, (int)r.StatusCode);
        Assert.Equal(["GET"], r.Content.Headers.Allow);   // HttpClient files Allow under the content headers
        Assert.Contains("`GET /studio/pick-probe`", File.ReadAllText(Repo("docs/agent-rules/adversarial-qa.md")));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-27")]
    public async Task Probe_paths_are_scrubbed()
    {
        studio.ProbeBody = new { models = new[] { new { file = @"C:\Users\someone\mods\Outfit\top.mdl" } } };
        var r = await f.Client.GetAsync("/studio/pick-probe?model=top");
        var text = await r.Content.ReadAsStringAsync();
        Assert.Equal(200, (int)r.StatusCode);
        Assert.DoesNotContain("someone", text);
        Assert.Contains("top.mdl", text);
    }

    // ── the query ──

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-24")]
    public async Task Bad_screen_point_is_invalid()
    {
        foreach (var q in new[] { Q(("x", "abc"), ("y", "1")), Q(("x", "NaN"), ("y", "1")), Q(("x", "1")), Q(("x", "-1"), ("y", "1")),
                                  Q(("x", "Infinity"), ("y", "2")) })
        {
            var (request, error) = HarnessStudio.ParsePickProbe(q);
            Assert.Null(request);
            Assert.NotNull(error);
        }
        Assert.Equal("invalid-field", Code((await f.Get("/studio/pick-probe?x=abc&y=1")).Body));
        Assert.Empty(studio.Probes);
        // The viewport bound is the game's, checked where it is known: on the framework thread.
        Assert.Contains("if (point.X >= viewport.X || point.Y >= viewport.Y)\n                return ProbeRefused(400, \"invalid-field\"",
                        Harness().Replace("\r\n", "\n"));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-25")]
    public void Aim_forms_are_exclusive()
    {
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("x", "1"), ("y", "1"), ("model", "top"))).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q()).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("attribute", "atr_a"))).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("index", "2"))).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("x", "1"), ("y", "1"), ("index", "2"))).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("model", "top"), ("colour", "red"))).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("model", "top"), ("attribute", ""))).Request);
        Assert.NotNull(HarnessStudio.ParsePickProbe(Q(("model", "top"))).Request);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-23")]
    public void Index_out_of_range_is_invalid()
    {
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("model", "top"), ("index", "-1"))).Request);
        Assert.Null(HarnessStudio.ParsePickProbe(Q(("model", "top"), ("index", "two"))).Request);
        var (t, error) = LiveBrush.AimTriangle(5, [0, 0, 0, 0, 0], [], null, 5);
        Assert.Null(t);
        Assert.Contains("5 triangles", error);
    }

    // ── the pure parts ──

    private static readonly string[] Names = ["atr_a", "atr_b"];
    private static readonly uint[] Masks = [0b01, 0, 0b01, 0b10, 0b01];

    [Fact, Trait("Plan", "AC-pick-hidden-parts-7")]
    public void Aim_triangle_picks_the_middle_or_the_index_among_attribute_triangles()
    {
        Assert.Equal(2, LiveBrush.AimTriangle(5, Masks, Names, null, null).Triangle);      // the middle of all five
        Assert.Equal(2, LiveBrush.AimTriangle(5, Masks, Names, "atr_a", null).Triangle);   // the middle of 0, 2, 4
        Assert.Equal(4, LiveBrush.AimTriangle(5, Masks, Names, "atr_a", 2).Triangle);
        Assert.Equal(3, LiveBrush.AimTriangle(5, Masks, Names, "atr_b", null).Triangle);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-21")]
    public void Aim_uses_the_unfiltered_read()
    {
        // Every triangle counts, hidden or not: the aim reads the file whole.
        Assert.Equal(0, LiveBrush.AimTriangle(5, Masks, Names, "atr_a", 0).Triangle);
        Assert.Contains("ModelSkinReader.Read(bytes, shapes, LiveCharacter.GamePathOf(penumbra, name) ?? name, null, out masks, out names)",
                        Member(Harness(), "private SkinnedMesh? ProbeRead("));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-22")]
    public void Unknown_attribute_is_refused_with_the_list()
    {
        var (t, error) = LiveBrush.AimTriangle(5, Masks, Names, "atr_z", null);
        Assert.Null(t);
        Assert.StartsWith("attribute-not-on-model", error);
        Assert.Contains("its attributes: {string.Join(\", \", names)}", Harness());
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-26")]
    public void Model_match_exact_then_unique_substring()
    {
        var worn = new List<(string File, string? GamePath)>
        {
            ("chara/human/c0101/obj/hair/h0181/model/c0101h0181_hir.mdl", null),
            (@"E:\mods\Shirt\top.mdl", "chara/equipment/e0001/model/c0101e0001_top.mdl"),
            (@"E:\mods\Shirt\top.mdl.bak", null),
        };
        Assert.Equal((0, (string?)null), LiveBrush.MatchModel(worn, "h0181"));
        Assert.Equal((1, (string?)null), LiveBrush.MatchModel(worn, @"E:\mods\Shirt\top.mdl"));                          // exact wins
        Assert.Equal((1, (string?)null), LiveBrush.MatchModel(worn, "CHARA/EQUIPMENT/E0001/MODEL/C0101E0001_TOP.MDL"));  // game path, any case
        Assert.Equal((-1, "model-ambiguous"), LiveBrush.MatchModel(worn, "Shirt"));
        Assert.Equal((-1, "model-not-worn"), LiveBrush.MatchModel(worn, "h9999"));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-17")]
    public void Aim_ray_prefers_the_screen_ray()
    {
        var screen = (new Vector3(1, 2, 3), new Vector3(0, 0, -1));
        Assert.Equal(("screen", screen.Item1, screen.Item2), LiveBrush.AimRay(screen, Vector3.Zero, new Vector3(0, 0, 5)));
        var (kind, origin, dir) = LiveBrush.AimRay(null, new Vector3(0, 0, 10), new Vector3(0, 0, 4));
        Assert.Equal("camera-fallback", kind);
        Assert.Equal(new Vector3(0, 0, 10), origin);
        Assert.Equal(new Vector3(0, 0, -1), dir);
        Assert.Contains("screen = rayKind == \"screen\" ? s : null;", Harness());
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-7")]
    public void Click_verdict_follows_update_order()
    {
        Assert.Equal((false, (string?)null), LiveBrush.ClickVerdict(true, true, false, false, targetClaims: true, "a"));
        Assert.Equal((true, "a"), LiveBrush.ClickVerdict(true, true, false, false, targetClaims: false, "a"));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-18")]
    public void No_target_means_pick_follows_its_own_gates()
    {
        Assert.Equal((true, "a"), LiveBrush.ClickVerdict(true, false, false, false, false, "a"));
        Assert.Null(LiveBrush.PickExclude(false, null));
        Assert.Null(LiveBrush.PickExclude(true, null));
        Assert.Contains("stale = !brushArmed", Harness());   // a target left from an earlier arming says so
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-19")]
    public void Unbuilt_target_never_claims()
    {
        Assert.Contains("claims = brushArmed && ready && hit != null;", Harness());
        Assert.Equal((false, "not-built"), LiveBrush.TargetReadiness(null, "k|", "k|", 0));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-20")]
    public void Unarmed_pick_reports_winner_but_picks_nothing()
        => Assert.Equal((false, (string?)null), LiveBrush.ClickVerdict(false, false, false, false, false, "a"));

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-31")]
    public void Target_is_a_pick_candidate_when_the_brush_is_not_armed()
    {
        Assert.Null(LiveBrush.PickExclude(false, "top"));
        Assert.Equal("top", LiveBrush.PickExclude(true, "top"));
        Assert.Equal((true, "top.mdl"), LiveBrush.ClickVerdict(true, false, false, false, targetClaims: true, "top.mdl"));
        Assert.Contains("var exclude = PickExclude(brushArmed, targetKey);", Harness());
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-32")]
    public void Painting_blocks_pick() => Assert.False(LiveBrush.ClickVerdict(true, true, true, false, false, "a").PickRuns);

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-33")]
    public void Capturing_gizmo_blocks_pick()
    {
        Assert.False(LiveBrush.ClickVerdict(true, true, false, true, false, "a").PickRuns);
        Assert.True(LiveBrush.ClickVerdict(true, false, false, true, false, "a").PickRuns);   // no brush, no gizmo to hold the mouse
    }

    private static SkinnedMesh Mesh()
        => ModelSkinReader.Read(SyntheticModel.Build(["atr_a"], new SyntheticModel.Mesh("/mt_c0201e0001_top_a.mtrl", new SyntheticModel.Sub(0))),
                                null, null)!;

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-34")]
    public void Mismatched_solve_is_not_ready()
    {
        var m = Mesh();
        int n = m.VertexCount * 3;
        Assert.Equal((true, (string?)null), LiveBrush.TargetReadiness(m, "k|s", "k|s", n));
        Assert.Equal((false, "unreadable"), LiveBrush.TargetReadiness(m, "k|s", "k|s", n + 3));
        Assert.Equal((false, "not-built"), LiveBrush.TargetReadiness(m, "k|other", "k|s", n));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-36")]
    public void Grafted_target_has_no_flags()
    {
        var m = Mesh();
        int n = m.VertexCount * 3;
        Assert.Equal((true, (string?)null), LiveBrush.TargetReadiness(m, "k|grafted", "k|grafted", n));
        Assert.Equal((false, "not-built"), LiveBrush.TargetReadiness(m, "k|s", "k|grafted", n));
        var probe = Member(Harness(), "internal StudioPickProbeOutcome Probe(");
        Assert.Contains("grafted ? targetKey + \"|grafted\"", probe);
        Assert.Contains("bool[] flags = [];\n                if (!grafted)", probe.Replace("\r\n", "\n"));
    }

    // ── the source: the shipped paths, and nothing written ──

    private static string Repo(string relative, [CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", relative);

    private static string Harness() => File.ReadAllText(Repo("Proteus/Gui/LiveBrush.Harness.cs"));
    private static string Brush() => File.ReadAllText(Repo("Proteus/Gui/LiveBrush.cs"));
    private static string Panel() => File.ReadAllText(Repo("Proteus/Gui/PartsPanel.Harness.cs"));

    /// <summary>A member's body from its signature: a block, or an expression body up to its semicolon.</summary>
    private static string Member(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int brace = source.IndexOf('{', at), arrow = source.IndexOf("=>", at, StringComparison.Ordinal);
        if (arrow >= 0 && (brace < 0 || arrow < brace)) return source[at..(source.IndexOf(';', arrow) + 1)];
        int depth = 0;
        for (int i = brace; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[at..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    /// <summary><paramref name="code"/> with every anonymous object (<c>new { … }</c>) taken out: its member initialisers
    /// are answer fields, not assignments.</summary>
    private static string WithoutAnonymous(string code)
    {
        var m = Regex.Match(code, @"new\s*\{");
        while (m.Success)
        {
            int open = m.Index + m.Length - 1, depth = 0, end = open;
            for (int i = open; i < code.Length; i++)
            {
                if (code[i] == '{') depth++;
                else if (code[i] == '}' && --depth == 0) { end = i; break; }
            }
            code = code[..m.Index] + "ANON" + code[(end + 1)..];
            m = Regex.Match(code, @"new\s*\{");
        }
        return code;
    }

    private static readonly string[] FrameFields =
    [
        "Problem", "meshKey", "target", "hiddenTriangle", "Hovering", "brushArmedFrame", "pickArmedFrame", "modsRoot", "pickWorld",
        "world", "edited", "Cursor", "MouseRay", "ToViewer", "StrokeEnded", "Painting", "strokeUnskin", "moveSkin", "moveUnskin",
        "anchorVertex", "anchorPivot",
    ];

    private static readonly string[] ForbiddenCalls =
    [
        @"seeThrough\.Get", @"\bEnsureTarget\(", @"\bEnsureGrafted\(", @"\bonPicked\b", @"(?<![\w.])pose\.Read", @"\bFillEdited\(m\)",
        @"FillEdited\(m, edited\)", @"\bEndIfPainting\(", @"SetNextFrameWantCaptureMouse", @"GetBackgroundDrawList", @"\bAddCircle\(",
        @"\bAddText\(", @"\bAddTriangleFilled\(", @"File\.Write", @"File\.Delete", @"penumbra\.(Set|Add|Remove|Redraw)",
        @"volume!?\.(?!Positions\(\))\w+", @"\bHarnessSync\(", @"ref (pickWorld|world|edited)\b",
    ];

    [Fact, Trait("Plan", "AC-pick-hidden-parts-8"), Trait("Plan", "EDGE-pick-hidden-parts-28")]
    public void Probe_writes_nothing()
    {
        var brush = Brush();
        var scopes = new Dictionary<string, string>
        {
            ["LiveBrush.Harness.cs"] = Harness(),
            ["PickModel"] = Member(brush, "private PickCandidate? PickModel("),
            ["IsTargetModel"] = Member(brush, "private bool IsTargetModel("),
            ["FillEdited"] = Member(brush, "private void FillEdited(SkinnedMesh m, Vector3[] into)"),
            ["PickProbe"] = Member(Panel(), "StudioPickProbeOutcome IStudioHarness.PickProbe("),
        };
        foreach (var (scope, raw) in scopes)
        {
            var code = WithoutAnonymous(raw);
            foreach (var field in FrameFields)
                Assert.False(Regex.IsMatch(code, $@"(?<![\w.])(this\.)?{field}\s*(=(?![=>])|\+=|-=|\+\+|--)"),
                             $"{scope} assigns {field}");
            foreach (var call in ForbiddenCalls)
            {
                // PickModel poses into its own parameters: that is how the frame and the probe share it.
                Assert.False(Regex.IsMatch(code, call), $"{scope} calls {call}");
            }
            if (scope != "PickModel") Assert.False(Regex.IsMatch(code, @"(?<![\w.])poser\.Pose"), $"{scope} poses with the shared poser");
        }
        // The racial deformer is a cache a frame fills, and only through the frame's own guard.
        var probe = Harness();
        Assert.Contains("if (!pbdTried) { pbdTried = true; pbd = LiveCharacter.LoadPbd(penumbra, data, log); }", probe);
        Assert.Single(Regex.Matches(probe, @"(?<![\w.])pbd\s*=(?!=)"));
        Assert.Contains("new LivePose()", probe);
        Assert.Contains("new LiveMeshPoser()", probe);
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-8")]
    public void PickModel_reads_modsRoot_and_pbd_only_from_parameters()
    {
        var brush = Brush();
        var pick = Member(brush, "private PickCandidate? PickModel(");
        Assert.Contains("string modsRoot, PbdFile? pbd", pick);
        Assert.Contains("ref Vector3[] posedBuffer", pick);
        Assert.Contains("if (posedBuffer.Length < m.VertexCount) posedBuffer = new Vector3[m.VertexCount];", pick);
        Assert.DoesNotContain("this.modsRoot", pick);
        Assert.DoesNotContain("this.pbd", pick);
        Assert.Contains("ref pickWorld", Member(brush, "private void UpdatePick("));
        Assert.Contains("liveBrush.Probe(request, penumbra.GetModDirectory())", Member(Panel(), "StudioPickProbeOutcome IStudioHarness.PickProbe("));
        Assert.Contains("PickModel(model, exclude, probeModsRoot, pbd, origin, dir, probePose, probePoser, ref probePick, out var excluded)", Harness());
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-7")]
    public void Probe_uses_the_shipped_paths()
    {
        // Probe's inline branches (unsafe body, not runnable headless): what feeds winnerWithHidden, the not-worn
        // reason, MatchModel's errors as statuses, and the cache's all-hidden vs unreadable label.
        var probeText = Harness().Replace("\r\n", "\n");
        Assert.Contains("if (excluded is null or \"all-hidden\") { withHiddenHits.Add(withHidden); withHiddenFiles.Add(w.File); }", probeText);
        Assert.Contains("var (ready, reason) = expectedKey == null ? (false, \"not-worn\")", probeText);
        Assert.Contains("if (matchError == \"model-ambiguous\")\n                return ProbeRefused(409, matchError,", probeText);
        Assert.Contains("return ProbeRefused(404, \"model-not-worn\",", probeText);
        Assert.Contains("excluded = pickCache.KnownEmpty(key) ? \"all-hidden\" : \"unreadable\"; return null;", Brush());

        var brush = Brush();
        var update = Member(brush, "private void UpdatePick(");
        Assert.Contains("PickModel(", update);
        Assert.Contains("NearestPick(hits)", update);
        var probe = Member(Harness(), "internal StudioPickProbeOutcome Probe(");
        Assert.Contains("NearestPick(pickHits)", probe);
        Assert.Contains("var rule = RuleFor(moveTools, polygonClicked != null && polygonPickable != null, hideLocked);", probe);
        Assert.Contains("hit = TargetHitOn(m, probeWorld, rule, origin, dir, flags);", probe);
        Assert.Contains("hiddenForBrush = HiddenAttributes(drawn, drawn->ModelResourceHandle, includeVariants: false);", probe);
        Assert.Contains("flags = ModelSkinReader.HiddenTriangles(target.Masks, target.AttrNames, hiddenForBrush);", probe);
        Assert.Contains("probePoser.Pose(m, probePose, pbd, probeWorld, 0, probeEdited);", probe);
        Assert.Contains("FillEdited(m, probeEdited);", probe);
        // The live tools and the probe hit the target through one helper, with the Move tools' polygon filter as before.
        var on = Member(brush, "private LiveMeshHit? TargetHitOn(");
        Assert.Contains("TargetRuleHit(rule, posed, m.Triangles, origin, dir, hidden, t => LockedTriangle(m, t), SkinBlocks,", on);
        Assert.Contains("skinMoves ? [] : skinTriangle,", on);
        Assert.Contains("polygonPickable is { } pickable ? t => pickable(PolygonOf(m, t)) : null", on);
        Assert.Contains("(o, d) => TargetHitOn(m, world, rule, o, d, hiddenTriangle)", Member(brush, "private LiveMeshHit? MouseTargetHit("));
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-10")]
    public void Probe_is_harness_only()
        => Assert.StartsWith("#if PROTEUS_TEST_HARNESS", Harness());
}
