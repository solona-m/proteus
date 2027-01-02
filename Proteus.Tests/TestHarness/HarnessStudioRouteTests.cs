using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// The Studio routes over the real server with a scripted Studio: forwarding, refusals, gates, the session, and the
/// Studio step of put-back.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessStudioRouteTests : IDisposable
{
    private readonly HarnessFixture f = new();
    private readonly FakeStudio studio;

    public HarnessStudioRouteTests()
    {
        studio = f.Game.UseStudio();
        f.AddMod();
    }

    public void Dispose() => f.Dispose();

    private Task<(int Status, System.Text.Json.JsonElement Body)> Open(string json = """{"mod":"outfit","model":"chara/model/top.mdl","show":true}""")
        => f.Post("/actions/studio-open", json);

    private static string Code(System.Text.Json.JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    [Trait("Plan", "AC-studio-freeze-9")]
    [Trait("Plan", "EDGE-studio-freeze-7")]
    [Trait("Plan", "EDGE-studio-freeze-37")]
    public async Task Set_freeze_records_the_override_and_put_back_clears_it()
    {
        await Open();
        f.Game.FreezeConfig = true;
        var (status, body) = await f.Post("/actions/studio-set", """{"freeze":false}""");
        Assert.Equal(200, status);
        Assert.False(body.GetProperty("applied").GetProperty("freeze").GetBoolean());
        Assert.False(f.Game.FreezeOverrideValue);
        Assert.Contains("the freeze override", f.Changes.Leftovers());
        var (_, state) = await f.Get("/state");
        var rec = state.GetProperty("harnessChanges").GetProperty("freezeOverride");
        Assert.False(rec.GetProperty("enabled").GetBoolean());
        Assert.True(rec.GetProperty("before").GetBoolean());   // the user's setting before the first set

        var (_, report) = await f.Post("/actions/put-back", "{}");
        Assert.Equal("cleared", report.GetProperty("output").GetProperty("freeze").GetProperty("result").GetString());
        Assert.Null(f.Game.FreezeOverrideValue);
        Assert.True(f.Game.FreezeConfig);   // never written
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-11")]
    public async Task Studio_Get_ShapesTheState()
    {
        await Open();
        var (status, body) = await f.Get("/studio");
        Assert.Equal(200, status);
        foreach (var field in new[] { "open", "tool", "mode", "view", "settings", "effective", "parts", "chosen", "all", "help", "edit", "status", "session" })
            Assert.True(body.TryGetProperty(field, out _), field);
        Assert.False(body.TryGetProperty("drawer", out _));
        // #86: the falloff is reported (settings) and how far it reaches now (effective; 0 where it does not apply).
        Assert.True(body.GetProperty("settings").TryGetProperty("falloffMm", out _));
        Assert.True(body.GetProperty("effective").TryGetProperty("falloffMm", out _));
        Assert.True(body.GetProperty("parts")[0].GetProperty("moves").GetBoolean());
        var session = body.GetProperty("session");
        Assert.Equal("Outfit", session.GetProperty("modDir").GetString());
        Assert.Equal(1, session.GetProperty("editVersion").GetInt32());
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-12")]
    public async Task Open_OpensTheModel_AndShows()
    {
        var (status, body) = await Open();
        Assert.Equal(200, status);
        var (mod, model, show) = Assert.Single(studio.Opens);
        Assert.Equal(("Outfit", "chara/model/top.mdl", true), (mod, model, show));   // folder matched case-insensitively
        Assert.True(f.Changes.HasStudioSession);
        Assert.Equal("Outfit", body.GetProperty("session").GetProperty("modDir").GetString());
    }

    [Theory]
    [Trait("Plan", "AC-move-all-parts-12")]
    [Trait("Plan", "EDGE-move-all-parts-18")]
    [Trait("Plan", "EDGE-move-all-parts-19")]
    [Trait("Plan", "EDGE-move-all-parts-26")]
    [InlineData("managed", 400, "managed-mod")]
    [InlineData("unknown", 404, "mod-not-found")]
    [InlineData("has-edits", 409, "studio-has-edits")]
    [InlineData("busy-studio", 409, "studio-busy")]
    [InlineData("legacy", 409, "legacy-mod")]
    [InlineData("no-model", 404, "model-not-in-mod")]
    [InlineData("auto-refit", 409, "auto-refit-busy")]
    public async Task Open_Refusals(string why, int expected, string code)
    {
        string mod = "Outfit";
        switch (why)
        {
            case "managed": mod = f.Game.ManagedModDir; f.Game.ModFolders[mod] = mod; break;
            case "unknown": mod = "Nope"; break;
            case "has-edits": studio.OpenRefusal = new StudioRefusal(409, "studio-has-edits", "edits"); break;
            case "busy-studio": studio.OpenRefusal = new StudioRefusal(409, "studio-busy", "busy"); break;
            case "legacy": studio.OpenRefusal = new StudioRefusal(409, "legacy-mod", "legacy"); break;
            case "no-model": studio.OpenRefusal = new StudioRefusal(404, "model-not-in-mod", "models: top.mdl (chara/x.mdl)"); break;
            case "auto-refit": f.Game.Activity = new Proteus.Services.AutoRefitWatcher.ActivitySnapshot(false, 1, false, false); break;
        }
        var (status, body) = await Open($$"""{"mod":"{{mod}}","model":"top.mdl"}""");
        Assert.Equal(expected, status);
        Assert.Equal(code, Code(body));
        Assert.False(f.Changes.HasStudioSession);
        if (why is "managed" or "unknown" or "auto-refit") Assert.Empty(studio.Opens);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-30")]
    public async Task Stopping_503()
    {
        await Open();
        f.Changes.BeginStop();
        foreach (var (path, json) in new[] { ("/actions/studio-open", """{"mod":"Outfit","model":"top.mdl"}"""),
                                             ("/actions/studio-set", """{"mode":"all"}"""),
                                             ("/actions/studio-drag", """{"offsetMm":[1,0,0]}""") })
        {
            var (status, body) = await f.Post(path, json);
            Assert.Equal(503, status);
            Assert.Equal("harness-stopping", Code(body));
        }
        Assert.Equal(200, (await f.Post("/actions/put-back", "{}")).Status);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-13")]
    [Trait("Plan", "EDGE-move-all-parts-25")]
    public async Task Set_ForwardsAndAnswersState()
    {
        await Open();
        studio.LockResults = [("1.1", "locked"), ("1.4", "refused")];
        studio.Chosen = false;
        var (status, body) = await f.Post("/actions/studio-set", """{"tool":"rotate","mode":"all","lock":["1.1","1.4"],"part":"1.2"}""");
        Assert.Equal(200, status);
        var set = Assert.Single(studio.Sets);
        Assert.Equal(("rotate", "all", "1.2"), (set.Tool, set.Mode, set.Part));
        Assert.Equal(["locked", "refused"], body.GetProperty("locks").EnumerateArray().Select(l => l.GetProperty("result").GetString()));
        Assert.False(body.GetProperty("chosen").GetBoolean());
        Assert.Equal("rotate", body.GetProperty("state").GetProperty("tool").GetString());
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-14")]
    public async Task Drag_ForwardsAndAnswers()
    {
        await Open();
        foreach (var json in new[] { """{"offsetMm":[5,0,0]}""", """{"axis":"y","degrees":20}""", """{"factor":1.2}""", """{"undo":true}""" })
        {
            var (status, body) = await f.Post("/actions/studio-drag", json);
            Assert.Equal(200, status);
            foreach (var field in new[] { "kind", "moved", "nodes", "worstMm", "pivot", "saved", "status", "state" })
                Assert.True(body.TryGetProperty(field, out _), field);
        }
        Assert.Equal(["move", "rotate", "scale", "undo"], studio.Drags.Select(d => d.Request.Kind));
        // The session hands the files it saved so far to the next drag, and records their hashes.
        Assert.Empty(studio.Drags[0].HarnessFiles);
        Assert.Equal(["chara/model/top.mdl"], studio.Drags[1].HarnessFiles);
        Assert.Equal("AA", f.Changes.StudioSessionNow!.Files["chara/model/top.mdl"]);
        Assert.Equal(studio.EditVersion, f.Changes.StudioSessionNow.EditVersion);
    }

    [Theory]
    [Trait("Plan", "EDGE-move-all-parts-22")]
    [Trait("Plan", "EDGE-move-all-parts-24")]
    [Trait("Plan", "EDGE-move-all-parts-27")]
    [InlineData("nothing-to-move")]
    [InlineData("wrong-tool")]
    [InlineData("nothing-to-undo")]
    public async Task Drag_Refusals(string code)
    {
        await Open();
        studio.Status = "Nothing ticked can move: it is all skin or locked.";
        studio.DragRefusal = new StudioRefusal(409, code, studio.Status);
        var (status, body) = await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""");
        Assert.Equal(409, status);
        Assert.Equal(code, Code(body));
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-32")]
    public async Task Drag_SaveFailed()
    {
        await Open();
        studio.Saved = false;
        studio.StatusIsError = true;
        studio.Status = @"Could not write C:\Users\someone\mods\Outfit\top.mdl";
        var (status, body) = await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""");
        Assert.Equal(200, status);
        Assert.False(body.GetProperty("saved").GetBoolean());
        Assert.True(body.GetProperty("status").GetProperty("isError").GetBoolean());
        Assert.DoesNotContain("someone", body.GetProperty("status").GetProperty("text").GetString());
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-c-50")]
    public async Task StudioSet_falloffMm_reaches_the_studio_and_out_of_range_is_400()
    {
        await Open();
        var (ok, answer) = await f.Post("/actions/studio-set", """{"falloffMm":80}""");
        Assert.Equal(200, ok);
        Assert.Equal(80f, studio.Sets[^1].FalloffMm);
        Assert.Equal(80f, answer.GetProperty("applied").GetProperty("falloffMm").GetSingle());   // echoed as applied
        int sets = studio.Sets.Count;
        foreach (var bad in new[] { """{"falloffMm":0}""", """{"falloffMm":301}""", """{"falloffMm":"80"}""" })
        {
            var (status, body) = await f.Post("/actions/studio-set", bad);
            Assert.Equal((400, "invalid-field"), (status, Code(body)));
        }
        Assert.Equal(sets, studio.Sets.Count);   // a refused body changes nothing
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-20")]
    public async Task SetAndDrag_StudioChanged_OrNoSession()
    {
        var (s0, b0) = await f.Post("/actions/studio-set", """{"mode":"all"}""");
        Assert.Equal((409, "no-studio-session"), (s0, Code(b0)));
        await Open();
        studio.OpenFile = "other.mdl";   // the user opened another model
        foreach (var (path, json) in new[] { ("/actions/studio-set", """{"mode":"all"}"""), ("/actions/studio-drag", """{"offsetMm":[1,0,0]}""") })
        {
            var (status, body) = await f.Post(path, json);
            Assert.Equal((409, "studio-changed"), (status, Code(body)));
        }
        Assert.Empty(studio.Sets);
        Assert.Empty(studio.Drags);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    [Trait("Plan", "EDGE-move-all-parts-21")]
    public async Task SetAndDrag_RefusedOnceTheUserTouchedTheModel_NothingRecorded()
    {
        await Open();
        await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""");
        var session = f.Changes.StudioSessionNow!;
        var (files, version) = (session.Files.ToDictionary(x => x.Key, x => x.Value), session.EditVersion);
        // The user brushed the harness's model since: set and drag refuse, and the session keeps what the harness wrote.
        studio.Touched = "hash-changed";
        foreach (var (path, json) in new[] { ("/actions/studio-set", """{"tool":"rotate"}"""), ("/actions/studio-drag", """{"offsetMm":[1,0,0]}""") })
        {
            var (status, body) = await f.Post(path, json);
            Assert.Equal((409, "studio-changed"), (status, Code(body)));
        }
        Assert.Equal(version, session.EditVersion);
        Assert.Equal(files, session.Files);
        Assert.Single(studio.Drags);
        Assert.Empty(studio.Sets);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-22")]
    public async Task RefusedDrag_LeavesTheSessionAsItWas()
    {
        await Open();
        int version = f.Changes.StudioSessionNow!.EditVersion;
        studio.DragRefusal = new StudioRefusal(409, "wrong-tool", "rotate");
        studio.EditVersion = 99;
        await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""");
        Assert.Equal(version, f.Changes.StudioSessionNow.EditVersion);
        Assert.Empty(f.Changes.StudioSessionNow.Files);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-35")]
    public async Task Status_Scrubbed()
    {
        f.Names.AddAll([], "Wyn Torrent");
        studio.Status = @"Saved for Wyn Torrent in C:\Users\someone\mods\Outfit";
        await Open();
        var (_, body) = await f.Get("/studio");
        var text = body.GetRawText();
        Assert.DoesNotContain("Wyn Torrent", text);
        Assert.DoesNotContain("someone", text);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-35")]
    public async Task NameScrub_LeavesKeysAndFoldersIntact()
    {
        // A collection called "Parts" or "Outfit" must not rename the body's keys, the mod folder or a part label.
        f.Names.AddAll(["Parts", "Outfit", "Mode"], null);
        await Open();
        var (_, body) = await f.Get("/studio");
        Assert.True(body.TryGetProperty("parts", out _));
        Assert.True(body.TryGetProperty("mode", out _));
        Assert.Equal("Outfit", body.GetProperty("session").GetProperty("modDir").GetString());
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-26")]
    public async Task OpenSetDrag_RefusedWhileAJobRuns()
    {
        Assert.True(f.Jobs.TryReserve());
        try
        {
            Assert.Equal("busy", Code((await Open()).Body));
            Assert.Empty(studio.Opens);
        }
        finally { f.Jobs.Release(); }
        await Open();
        Assert.True(f.Jobs.TryReserve());
        try
        {
            Assert.Equal("busy", Code((await f.Post("/actions/studio-set", """{"mode":"all"}""")).Body));
            Assert.Equal("busy", Code((await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""")).Body));
            Assert.Equal(200, (await f.Get("/studio")).Status);
        }
        finally { f.Jobs.Release(); }
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-26")]
    public async Task SetAndDrag_Gates()
    {
        await Open();
        f.Game.Activity = new Proteus.Services.AutoRefitWatcher.ActivitySnapshot(false, 1, false, false);
        Assert.Equal("auto-refit-busy", Code((await f.Post("/actions/studio-set", """{"mode":"all"}""")).Body));
        Assert.Equal("auto-refit-busy", Code((await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""")).Body));
        Assert.Equal(200, (await f.Get("/studio")).Status);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-23")]
    public async Task BadBodies_400_NothingCalled()
    {
        await Open();
        foreach (var (path, json) in new[] { ("/actions/studio-set", """{}"""), ("/actions/studio-set", """{"drawer":true}"""),
                                             ("/actions/studio-drag", """{"offsetMm":[1e9,0,0]}"""), ("/actions/studio-open", """{"mod":"Outfit"}""") })
            Assert.Equal(400, (await f.Post(path, json)).Status);
        Assert.Empty(studio.Sets);
        Assert.Empty(studio.Drags);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-16")]
    public async Task StudioRoutes_NeedTheToken()
    {
        using var anonymous = f.NewClient("wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/studio")).StatusCode);
        foreach (var path in new[] { "/actions/studio-open", "/actions/studio-set", "/actions/studio-drag" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(path, HarnessFixture.Json("{}"))).StatusCode);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-11")]
    public async Task StudioMembers_RunOnTheFrameworkThread()
    {
        await Open();
        await f.Get("/studio");
        await f.Post("/actions/studio-set", """{"mode":"all"}""");
        await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""");
        await f.Post("/actions/put-back", "{}");
        var members = f.Game.Calls.Select(c => c.Member).ToHashSet();
        foreach (var m in new[] { "View", "Open", "IsOpen", "Set", "Drag", "EndSession" }) Assert.Contains(m, members);
        Assert.All(f.Game.Calls, c => Assert.Equal(f.Dispatcher.ThreadId, c.Thread));
    }

    // ── hair flow ───────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-10")]
    public async Task Comb_smooth_uv_undo_and_read_back()
    {
        await Open();
        Assert.Equal(200, (await f.Post("/actions/studio-set", """{"tool":"flow"}""")).Status);
        foreach (var json in new[]
                 {
                     """{"points":[[0,1.6,0.1],[0,1.5,0.1]],"radiusMm":15,"strength":60,"toViewer":[0,0,2]}""",
                     """{"points":[[0,1.6,0.1]],"radiusMm":15,"strength":60,"toViewer":[0,0,1],"smooth":true}""",
                     """{"fromUv":true}""",
                 })
        {
            var (status, body) = await f.Post("/actions/studio-comb", json);
            Assert.Equal(200, status);
            foreach (var field in new[] { "kind", "changed", "meshesAdded", "meshesRefused", "saved", "status", "sample", "state" })
                Assert.True(body.TryGetProperty(field, out _), field);
            Assert.False(body.TryGetProperty("boneTurnDeg", out _));
        }
        var (_, screen) = await f.Post("/actions/studio-comb", """{"screen":[[100,100],[100,140]],"radiusMm":15,"strength":60}""");
        Assert.Equal(21.5f, screen.GetProperty("boneTurnDeg").GetSingle());
        Assert.Equal(1f, screen.GetProperty("sample")[0].GetProperty("after")[1].GetSingle());
        Assert.Equal(["points", "points", "uv", "screen"], studio.Combs.Select(c => c.Kind));
        Assert.Equal(System.Numerics.Vector3.UnitZ, studio.Combs[0].ToViewer);   // unit length
        Assert.True(studio.Combs[1].Smooth);

        // Recorded as a drag is, so put-back takes it out again; undo is the drag route's.
        Assert.Equal("AA", f.Changes.StudioSessionNow!.Files["chara/model/top.mdl"]);
        Assert.Equal(studio.EditVersion, f.Changes.StudioSessionNow.EditVersion);
        Assert.Equal(200, (await f.Post("/actions/studio-drag", """{"undo":true}""")).Status);

        var (read, flow) = await f.Get("/studio/flow?part=1.1&count=5");
        Assert.Equal(200, read);
        Assert.True(flow.GetProperty("sample")[0].GetProperty("set").GetBoolean());
        Assert.Equal(new StudioFlowRequest("1.1", 5), Assert.Single(studio.FlowReads));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-24")]
    [InlineData("""{}""")]
    [InlineData("""{"points":[[0,1,0]],"radiusMm":15,"strength":60,"toViewer":[0,0,1]}""")]
    [InlineData("""{"points":[[0,1,0],["NaN",1,0]],"radiusMm":15,"strength":60,"toViewer":[0,0,1]}""")]
    [InlineData("""{"points":[[0,1,0],[1e300,1,0]],"radiusMm":15,"strength":60,"toViewer":[0,0,1]}""")]
    [InlineData("""{"points":[[0,1,0],[0,2,0]],"radiusMm":15,"strength":60}""")]
    [InlineData("""{"points":[[0,1,0],[0,2,0]],"radiusMm":15,"strength":60,"toViewer":[0,0,0]}""")]
    [InlineData("""{"points":[[0,1,0],[0,2,0]],"radiusMm":0,"strength":60,"toViewer":[0,0,1]}""")]
    [InlineData("""{"points":[[0,1,0],[0,2,0]],"radiusMm":15,"strength":101,"toViewer":[0,0,1]}""")]
    [InlineData("""{"screen":[[1,1],[2,2]],"radiusMm":15,"strength":60,"toViewer":[0,0,1]}""")]
    [InlineData("""{"screen":[[-1,1],[2,2]],"radiusMm":15,"strength":60}""")]
    [InlineData("""{"screen":[[1,1],[2,2]],"radiusMm":15,"strength":60,"smooth":1}""")]
    [InlineData("""{"fromUv":false}""")]
    [InlineData("""{"fromUv":true,"radiusMm":15}""")]
    [InlineData("""{"fromUv":true,"other":1}""")]
    public async Task Comb_refuses_bad_input_before_changing_anything(string json)
    {
        await Open();
        var (status, body) = await f.Post("/actions/studio-comb", json);
        Assert.Equal((400, "invalid-field"), (status, Code(body)));
        Assert.Empty(studio.Combs);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-24")]
    public async Task Comb_takes_256_points_and_no_more_and_refusals_record_nothing()
    {
        await Open();
        string Stroke(int n) => "{\"screen\":[" + string.Join(",", Enumerable.Range(0, n).Select(i => $"[{i},1]")) + "],\"radiusMm\":15,\"strength\":60}";
        Assert.Equal(400, (await f.Post("/actions/studio-comb", Stroke(257))).Status);
        Assert.Equal(200, (await f.Post("/actions/studio-comb", Stroke(256))).Status);

        int version = f.Changes.StudioSessionNow!.EditVersion;
        foreach (var code in new[] { "wrong-tool", "not-hair", "off-model", "nothing-combed", "not-ready" })
        {
            studio.CombRefusal = new StudioRefusal(409, code, "no");
            Assert.Equal(code, Code((await f.Post("/actions/studio-comb", """{"fromUv":true}""")).Body));
        }
        Assert.Equal(version, f.Changes.StudioSessionNow.EditVersion);
        foreach (var query in new[] { "", "?part=", "?part=1.1&count=0", "?part=1.1&count=257", "?part=1.1&x=1" })
            Assert.Equal(400, (await f.Get("/studio/flow" + query)).Status);
        Assert.Empty(studio.FlowReads);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-24")]
    public void A_stroke_in_the_model_reaches_the_comb_as_it_was_given()
    {
        foreach (var eye in new[] { new System.Numerics.Vector3(0, 0, 1), new(0, 1, 0), new(1, -2, 0.5f) })
        {
            var (pixel, ray) = HarnessStudio.FlatView(eye);
            var (a, b) = (new System.Numerics.Vector3(0.02f, 1.6f, 0.1f), new System.Numerics.Vector3(-0.03f, 1.5f, 0.12f));
            var (ra, rb) = (ray(pixel(a))!.Value, ray(pixel(b))!.Value);
            var n = System.Numerics.Vector3.Normalize(eye);
            var flat = (b - a) - n * System.Numerics.Vector3.Dot(b - a, n);
            Assert.True(((rb.Origin - ra.Origin) - flat).Length() < 1e-5f);
            Assert.True(System.Numerics.Vector3.Dot(ra.Dir, n) < -0.999f);
        }
        var turned = System.Numerics.Matrix4x4.CreateRotationX(MathF.PI / 6f);
        Assert.Equal(30f, HarnessStudio.TurnDegrees(System.Numerics.Matrix4x4.Identity, turned), 2);
        Assert.Equal([0, 2, 4], HarnessStudio.Spread([0, 1, 2, 3, 4, 5], 3));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-17")]
    public async Task Shine_sets_reads_back_and_is_put_back()
    {
        await Open();
        studio.ShineResult = new StudioShineResult(60, [new StudioFile("chara/hair_m.tex", "CC")],
                                                   [new StudioShineSkip("chara/hair_n.tex", "OtherUse")], [], null);
        int version = f.Changes.StudioSessionNow!.EditVersion;
        var (status, body) = await f.Post("/actions/studio-shine", """{"percent":60}""");
        Assert.Equal(202, status);
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("studio-shine", job.GetProperty("kind").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, job.GetProperty("error").ValueKind);
        var result = job.GetProperty("result");
        Assert.Equal(60, result.GetProperty("percent").GetInt32());
        Assert.Equal("OtherUse", result.GetProperty("left")[0].GetProperty("reason").GetString());
        Assert.Equal([60], studio.Shines);

        // Recorded before the job ends, so put-back takes the texture out again; the model's own edit is as it was.
        Assert.Equal("CC", f.Changes.StudioSessionNow.Files["chara/hair_m.tex"]);
        Assert.Equal(version, f.Changes.StudioSessionNow.EditVersion);
        await f.Post("/actions/put-back", "{}");
        Assert.Equal("CC", Assert.Single(studio.Ended).Files["chara/hair_m.tex"]);
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-50")]
    [InlineData("""{}""")]
    [InlineData("""{"percent":-1}""")]
    [InlineData("""{"percent":101}""")]
    [InlineData("""{"percent":50.5}""")]
    [InlineData("""{"percent":"50"}""")]
    [InlineData("""{"percent":50,"file":"x.tex"}""")]
    public async Task Shine_refuses_bad_input_before_changing_anything(string json)
    {
        await Open();
        var (status, body) = await f.Post("/actions/studio-shine", json);
        Assert.Equal((400, "invalid-field"), (status, Code(body)));
        Assert.Empty(studio.Shines);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-50")]
    public async Task Shine_refusals_free_the_job_and_a_failed_texture_fails_it()
    {
        Assert.Equal("no-studio-session", Code((await f.Post("/actions/studio-shine", """{"percent":50}""")).Body));
        await Open();
        foreach (var code in new[] { "wrong-tool", "not-hair", "no-mask", "studio-busy" })
        {
            studio.ShineRefusal = new StudioRefusal(409, code, "no");
            Assert.Equal(code, Code((await f.Post("/actions/studio-shine", """{"percent":50}""")).Body));
        }
        Assert.Empty(f.Changes.StudioSessionNow!.Files);

        studio.ShineRefusal = null;
        studio.ShineResult = new StudioShineResult(50, [], [], [new StudioShineSkip("chara/hair_m.tex", "BackupMissing")], null);
        var (_, body) = await f.Post("/actions/studio-shine", """{"percent":50}""");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("write-failed", job.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("BackupMissing", job.GetProperty("result").GetProperty("failed")[0].GetProperty("reason").GetString());
    }

    // ── put back ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    public async Task PutBack_EndsTheStudioSession()
    {
        await Open();
        await f.Post("/actions/studio-drag", """{"offsetMm":[1,0,0]}""");
        var (status, body) = await f.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
        var entry = Assert.Single(body.GetProperty("studio").EnumerateArray());
        Assert.Equal(("reverted", "restored"), (entry.GetProperty("files").GetString(), entry.GetProperty("panel").GetString()));
        var ended = Assert.Single(studio.Ended);
        Assert.Equal("snapshot", ended.Snapshot);
        Assert.Equal("AA", ended.Files["chara/model/top.mdl"]);
        Assert.False(f.Changes.HasStudioSession);
        // After the hold and gear steps: the Studio is the last thing put back here.
        Assert.Equal("EndSession@framework", f.Game.Order.Last(o => o.StartsWith("EndSession", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    [Trait("Plan", "EDGE-move-all-parts-21")]
    [Trait("Plan", "EDGE-move-all-parts-29")]
    public async Task PutBack_TouchedModel_KeepsTheSession()
    {
        await Open();
        studio.EndAnswer = s => new StudioPutBack(s.ModDir, "changed", "changed", "hash-changed", true);
        var (_, body) = await f.Post("/actions/put-back", "{}");
        var entry = Assert.Single(body.GetProperty("studio").EnumerateArray());
        Assert.Equal("hash-changed", entry.GetProperty("code").GetString());
        Assert.True(f.Changes.HasStudioSession);   // still recorded, not an error
        Assert.Contains("Studio edits in Outfit", f.Changes.Leftovers());
        Assert.False(f.Changes.Empty);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-28")]
    [Trait("Plan", "EDGE-move-all-parts-36")]
    [Trait("Plan", "EDGE-move-all-parts-37")]
    public async Task PutBack_FailedThenRetry()
    {
        var (s0, b0) = await f.Post("/actions/put-back", "{}");
        Assert.Empty(b0.GetProperty("studio").EnumerateArray());   // no session: nothing
        await Open();
        studio.EndAnswer = s => new StudioPutBack(s.ModDir, "failed", "restored", "still-patched", true);
        await f.Post("/actions/put-back", "{}");
        Assert.True(f.Changes.HasStudioSession);
        studio.EndAnswer = s => new StudioPutBack(s.ModDir, "failed", "restored", "blocked:hat compatibility", true);
        var (_, blocked) = await f.Post("/actions/put-back", "{}");
        Assert.Equal("blocked:hat compatibility", blocked.GetProperty("studio")[0].GetProperty("code").GetString());
        studio.EndAnswer = null;
        await f.Post("/actions/put-back", "{}");
        Assert.False(f.Changes.HasStudioSession);
        Assert.Equal(3, studio.Ended.Count);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    public async Task HasStudioSession_Lifecycle_AndOneAtATime()
    {
        Assert.False(f.Changes.HasStudioSession);
        await Open();
        Assert.True(f.Changes.HasStudioSession);
        var (status, body) = await Open();
        Assert.Equal((409, "put-back-first"), (status, Code(body)));
        await f.Post("/actions/put-back", "{}");
        Assert.False(f.Changes.HasStudioSession);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    public void PutBack_AStepThrowing_DoesNotStopTheStudio()
    {
        f.Dispatcher.Run(() => f.Changes.StudioOpen("Outfit", "top.mdl", false));
        var collection = f.Game.Collection!.Value;
        f.Dispatcher.Run(() => f.Changes.Hold(collection, "Outfit", false, null));
        f.Game.ClearHoldThrows = true;
        var report = f.Dispatcher.Run(f.Changes.PutBack);
        Assert.Equal("failed", Assert.Single(report.Holds).Result);
        Assert.Equal("reverted", Assert.Single(report.Studio).Files);
        Assert.Single(studio.Ended);
    }
}
