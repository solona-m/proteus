using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// <c>POST /actions/studio-reconcile</c> and <c>POST /actions/studio-switch</c> over the real server with a scripted
/// Studio: the body, the session, the whole-mod backup taken before the panel call, the Studio's refusals, the job's
/// answer (scrubbed), and <c>restore {job}</c> undoing them.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessStudioPartsTests : IDisposable
{
    private readonly HarnessFixture f = new();
    private readonly FakeStudio studio;
    private readonly string root;

    public HarnessStudioPartsTests()
    {
        studio = f.Game.UseStudio();
        root = f.AddMod();
    }

    public void Dispose() => f.Dispose();

    private Task<(int Status, JsonElement Body)> Open()
        => f.Post("/actions/studio-open", """{"mod":"outfit","model":"chara/model/top.mdl"}""");

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    private string Top => Path.Combine(root, "chara", "model", "top.mdl");

    /// <summary>The panel call writes into the mod as a cleanup or Write would.</summary>
    private void WritesIntoTheMod()
        => studio.OnPartsCall = () =>
        {
            File.WriteAllText(Top, "tagged");
            Directory.CreateDirectory(Path.Combine(root, "Proteus", "parts-backup"));
            File.WriteAllText(Path.Combine(root, "Proteus", "parts.json"), "{\"Items\":[]}");
            File.WriteAllText(Path.Combine(root, "meta.json"), "{\"FileVersion\":3,\"Groups\":[]}");
        };

    public static TheoryData<string, string, string> BadBodies => new()
    {
        { "/actions/studio-reconcile", """{"reloadFirst":1}""", "reloadFirst" },
        { "/actions/studio-reconcile", """{"other":true}""", "other" },
        { "/actions/studio-switch", "{}", "name" },
        { "/actions/studio-switch", """{"name":"  ","parts":["1.1"]}""", "empty" },
        { "/actions/studio-switch", """{"name":"%%","parts":["1.1"]}""".Replace("%%", new string('x', 65)), "at most" },
        { "/actions/studio-switch", """{"name":"a\u0007b","parts":["1.1"]}""", "control" },
        { "/actions/studio-switch", """{"name":"Bow"}""", "parts" },
        { "/actions/studio-switch", """{"name":"Bow","parts":[]}""", "parts" },
        { "/actions/studio-switch", """{"name":"Bow","parts":["1.1","1.1"]}""", "repeat" },
        { "/actions/studio-switch", """{"name":"Bow","parts":["1.1"],"mod":"Other"}""", "mod" },
    };

    [Theory]
    [MemberData(nameof(BadBodies))]
    [Trait("Plan", "AC-ghost-part-switches-15")]
    [Trait("Plan", "AC-ghost-part-switches-16")]
    [Trait("Plan", "EDGE-ghost-part-switches-58")]
    [Trait("Plan", "EDGE-ghost-part-switches-62")]
    public async Task Routes_validate_the_body(string path, string json, string says)
    {
        await Open();
        var (status, body) = await f.Post(path, json);
        Assert.Equal(400, status);
        Assert.Equal("invalid-field", Code(body));
        Assert.Contains(says, body.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(studio.Reconciles);
        Assert.Empty(studio.Switches);
    }

    [Theory]
    [InlineData("/actions/studio-reconcile", "{}")]
    [InlineData("/actions/studio-switch", """{"name":"Bow","parts":["1.1"]}""")]
    [Trait("Plan", "AC-ghost-part-switches-15")]
    [Trait("Plan", "EDGE-ghost-part-switches-58")]
    public async Task StudioReconcile_route_refusals(string path, string json)
    {
        // No session.
        var (s0, b0) = await f.Post(path, json);
        Assert.Equal((409, "no-studio-session"), (s0, Code(b0)));

        await Open();
        // A job already running.
        Assert.True(f.Jobs.TryReserve());
        var (s1, b1) = await f.Post(path, json);
        Assert.Equal((409, "busy"), (s1, Code(b1)));
        f.Jobs.Release();

        // Auto refit working.
        f.Game.View = f.Game.View with { Busy = true };
        var (s2, b2) = await f.Post(path, json);
        Assert.Equal((409, "auto-refit-busy"), (s2, Code(b2)));
        f.Game.View = f.Game.View with { Busy = false };

        // Stopping.
        f.Changes.BeginStop();
        var (s3, b3) = await f.Post(path, json);
        Assert.Equal((503, "harness-stopping"), (s3, Code(b3)));

        Assert.Empty(studio.Reconciles);
        Assert.Empty(studio.Switches);
        Assert.Empty(f.Backups.List("Outfit"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-15")]
    public async Task StudioReconcile_backs_the_mod_up_before_the_panel_call_and_answers_its_outcome()
    {
        await Open();
        f.Names.AddAll([], "Wyn Torrent");
        int backupsAtCall = -1;
        studio.OnPartsCall = () => backupsAtCall = f.Backups.List("Outfit").Count(b => b.Meta.Kind == BackupKind.PartSwitch);
        studio.ReconcileResult = new StudioReconcileResult(
            "changed", null,
            new StudioReconciled(["Wyn Torrent's bow"], ["chara/model/top.mdl"], [new StudioBlockedFile("chara/model/other.mdl", "the brush", true)],
                                 ["chara/model/held.mdl"], true),
            true, true, @"Cleared for Wyn Torrent in C:\Users\someone\mods", false,
            new StudioSwitchesView([new StudioSwitchItem("Toggles (Body)", 43, "Body", false,
                                        [new StudioSwitchLine("Wyn Torrent", "a", ["varies"])], ["b"], [], ["chara/model/top.mdl"])],
                                   false, false, true));

        var (status, body) = await f.Post("/actions/studio-reconcile", """{"reloadFirst":true}""");
        Assert.Equal(202, status);
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);

        Assert.Equal("studio-reconcile", job.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind);
        Assert.Equal(1, backupsAtCall);   // complete, before the panel call
        Assert.Equal(JsonValueKind.Object, job.GetProperty("backup").ValueKind);
        var (req, session) = Assert.Single(studio.Reconciles);
        Assert.True(req.ReloadFirst);
        Assert.Equal("Outfit", session.ModDir);

        var result = job.GetProperty("result");
        Assert.Equal("changed", result.GetProperty("summary").GetString());
        Assert.True(result.GetProperty("reopened").GetBoolean());
        var done = result.GetProperty("done");
        Assert.Equal(["chara/model/top.mdl"], done.GetProperty("files").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["chara/model/held.mdl"], done.GetProperty("retry").EnumerateArray().Select(e => e.GetString()));
        Assert.True(done.GetProperty("manifestChanged").GetBoolean());
        Assert.Equal("a", result.GetProperty("switches").GetProperty("items")[0].GetProperty("switches")[0].GetProperty("letter").GetString());

        var raw = job.GetRawText();
        Assert.DoesNotContain("Wyn Torrent", raw);
        Assert.DoesNotContain("someone", raw);
    }

    [Theory]
    [InlineData(409, "studio-changed")]
    [InlineData(409, "dragging")]
    [Trait("Plan", "EDGE-ghost-part-switches-58")]
    public async Task StudioReconcile_panel_refusal_fails_the_job_with_its_code(int status, string code)
    {
        await Open();
        var before = File.ReadAllText(Top);
        studio.PartsRefusal = new StudioRefusal(status, code, "no");
        var (_, body) = await f.Post("/actions/studio-reconcile", "{}");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);

        Assert.Equal(code, job.GetProperty("error").GetProperty("code").GetString());
        Assert.Single(f.Backups.List("Outfit"));   // the backup, and nothing else written
        Assert.Equal(before, File.ReadAllText(Top));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-59")]
    public async Task StudioReconcile_held_back_reports_heldBy()
    {
        await Open();
        studio.ReconcileResult = new StudioReconcileResult("held-back", "jobs", null, false, false, null, false, null);
        var (_, body) = await f.Post("/actions/studio-reconcile", "{}");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);

        var result = job.GetProperty("result");
        Assert.Equal("held-back", result.GetProperty("summary").GetString());
        Assert.Equal("jobs", result.GetProperty("heldBy").GetString());
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-16")]
    [Trait("Plan", "EDGE-ghost-part-switches-63")]
    public async Task StudioSwitch_passes_a_write_refusal_back_as_ok_false()
    {
        await Open();
        studio.SwitchResult = new StudioSwitchResult(false, "A switch named Bow is already in this mod.", null, false, null, 0, [], [], null, null);
        var (status, body) = await f.Post("/actions/studio-switch", """{"name":" Bow ","parts":["1.1"]}""");
        Assert.Equal(202, status);
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);

        Assert.Equal("studio-switch", job.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind);
        var result = job.GetProperty("result");
        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Contains("already", result.GetProperty("message").GetString());
        var (req, _) = Assert.Single(studio.Switches);
        Assert.Equal("Bow", req.Name);   // trimmed
        Assert.Equal(["1.1"], req.Parts);
        Assert.Single(f.Backups.List("Outfit"));
    }

    [Theory]
    [InlineData("studio-changed")]
    [InlineData("studio-has-drags")]
    [InlineData("unknown-part")]
    [Trait("Plan", "AC-ghost-part-switches-16")]
    [Trait("Plan", "EDGE-ghost-part-switches-62")]
    public async Task StudioSwitch_panel_refusal_fails_the_job(string code)
    {
        await Open();
        studio.PartsRefusal = new StudioRefusal(code == "unknown-part" ? 404 : 409, code, "no");
        var (_, body) = await f.Post("/actions/studio-switch", """{"name":"Bow","parts":["9.9"]}""");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal(code, job.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-16")]
    [Trait("Plan", "EDGE-ghost-part-switches-62")]
    public void ParseSwitch_validation_and_SwitchRefusal_truth_table()
    {
        static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;
        Assert.Equal("Bow", HarnessStudio.ParseSwitch(J("""{"name":" Bow ","parts":["1.1","1.2"]}""")).Request!.Name);
        Assert.Null(HarnessStudio.ParseSwitch(J("""{"name":"","parts":["1.1"]}""")).Request);
        Assert.Null(HarnessStudio.ParseSwitch(J("""{"name":"Bow","parts":["1.1","1.1"]}""")).Request);
        Assert.Null(HarnessStudio.ParseSwitch(J("""{"name":3,"parts":["1.1"]}""")).Request);
        Assert.False(HarnessStudio.ParseReconcile(J("{}")).Request!.ReloadFirst);

        Assert.Null(HarnessStudio.SwitchRefusal(null, false, 0, null));
        Assert.Equal("studio-changed", HarnessStudio.SwitchRefusal("hash-changed", true, 1, "9.9")!.Code);
        Assert.Equal("dragging", HarnessStudio.SwitchRefusal(null, true, 1, "9.9")!.Code);
        Assert.Equal("studio-has-drags", HarnessStudio.SwitchRefusal(null, false, 1, "9.9")!.Code);
        var unknown = HarnessStudio.SwitchRefusal(null, false, 0, "9.9")!;
        Assert.Equal((404, "unknown-part"), (unknown.Status, unknown.Code));
    }

    [Theory]
    [InlineData("/actions/studio-reconcile", "{}")]
    [InlineData("/actions/studio-switch", """{"name":"Bow","parts":["1.1"]}""")]
    [Trait("Plan", "EDGE-ghost-part-switches-64")]
    [Trait("Plan", "AC-ghost-part-switches-16")]
    public async Task Restore_by_job_restores_a_PartSwitch_backup_byte_for_byte(string path, string json)
    {
        await Open();
        var meta = File.ReadAllBytes(Path.Combine(root, "meta.json"));
        var top = File.ReadAllBytes(Top);
        WritesIntoTheMod();
        var (_, body) = await f.Post(path, json);
        var id = body.GetProperty("job").GetString()!;
        await f.WaitJob(id);
        Assert.Equal("tagged", File.ReadAllText(Top));

        var (rs, rb) = await f.Post("/actions/restore", $$"""{"job":"{{id}}"}""");
        Assert.Equal(202, rs);
        var restore = await f.WaitJob(rb.GetProperty("job").GetString()!);
        Assert.Equal(JsonValueKind.Null, restore.GetProperty("error").ValueKind);

        Assert.Equal(top, File.ReadAllBytes(Top));
        Assert.Equal(meta, File.ReadAllBytes(Path.Combine(root, "meta.json")));
        Assert.False(File.Exists(Path.Combine(root, "Proteus", "parts.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "Proteus", "parts-backup")));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-64")]
    public async Task Restore_by_mod_alone_still_ignores_PartSwitch_backups()
    {
        await Open();
        var (_, body) = await f.Post("/actions/studio-reconcile", "{}");
        await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Single(f.Backups.List("Outfit"));

        var (status, answer) = await f.Post("/actions/restore", """{"mod":"Outfit"}""");
        Assert.Equal(404, status);
        Assert.Equal("no-backup", Code(answer));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-17")]
    [Trait("Plan", "EDGE-ghost-part-switches-69")]
    public async Task StudioView_lists_switches_liveBy_and_authorSwitched()
    {
        await Open();
        f.Names.AddAll([], "Wyn Torrent");
        studio.AuthorSwitched = true;
        studio.SwitchesView = new StudioSwitchesView(
            [new StudioSwitchItem("Toggles (Body)", 43, "Body", true,
                [new StudioSwitchLine("Bow", "a", ["imc", "varies"]), new StudioSwitchLine("Wyn Torrent", "b", []),
                 new StudioSwitchLine("Lace", "c", null)],
                ["d"], ["chara/model/held.mdl"], ["chara/model/top.mdl"])],
            true, false, true);

        var (status, body) = await f.Get("/studio");
        Assert.Equal(200, status);
        Assert.True(body.GetProperty("parts")[0].GetProperty("authorSwitched").GetBoolean());
        var sw = body.GetProperty("switches");
        Assert.True(sw.GetProperty("pending").GetBoolean());
        Assert.True(sw.GetProperty("harnessHeld").GetBoolean());
        var item = sw.GetProperty("items")[0];
        Assert.Equal(43, item.GetProperty("setId").GetInt32());
        Assert.True(item.GetProperty("adopted").GetBoolean());
        Assert.Equal(["d"], item.GetProperty("retired").EnumerateArray().Select(e => e.GetString()));
        var lines = item.GetProperty("switches");
        Assert.Equal(["imc", "varies"], lines[0].GetProperty("liveBy").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, lines[1].GetProperty("liveBy").GetArrayLength());       // dead
        Assert.Equal(JsonValueKind.Null, lines[2].GetProperty("liveBy").ValueKind);   // manifest unreadable
        Assert.DoesNotContain("Wyn Torrent", body.GetRawText());
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-69")]
    public void LiveBy_lists_exactly_the_detail_sets_holding_the_letter()
    {
        var d = new Proteus.Services.ImcEntrySource.DrivenDetail(Imc: 0b001, Varies: 0b011, ClearBesideUnknown: 0b110);
        Assert.Equal(["imc", "varies"], Proteus.Gui.PartsPanel.LiveBy(d, "a"));
        Assert.Equal(["varies", "clear-beside-unknown"], Proteus.Gui.PartsPanel.LiveBy(d, "b"));
        Assert.Equal(["clear-beside-unknown"], Proteus.Gui.PartsPanel.LiveBy(d, "c"));
        Assert.Empty(Proteus.Gui.PartsPanel.LiveBy(d, "d"));
        Assert.Empty(Proteus.Gui.PartsPanel.LiveBy(d, "z"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-61")]
    [Trait("Plan", "EDGE-ghost-part-switches-65")]
    public void The_panel_calls_record_the_session_after_the_pass_and_reload_first()
    {
        var src = File.ReadAllText(Path.Combine(Gui(), "PartsPanel.Harness.cs"));
        var reconcile = Body(src, "StudioReconcileOutcome IStudioHarness.Reconcile(");
        int reload = reconcile.IndexOf("penumbra.ReloadModDirectory(session.ModDir)", StringComparison.Ordinal);
        int pass = reconcile.IndexOf("RunReconcilePass(ignoreHarnessHold: true)", StringComparison.Ordinal);
        int record = reconcile.IndexOf("session.Record(", StringComparison.Ordinal);
        Assert.True(reload >= 0 && reload < pass && pass < record);
        Assert.DoesNotContain("harnessHeldMod = null", reconcile);

        var write = Body(src, "StudioSwitchOutcome IStudioHarness.WriteSwitch(");
        Assert.True(write.IndexOf("Commit();", StringComparison.Ordinal) < write.IndexOf("session.Record(", StringComparison.Ordinal));
        // The user's own staged switches are put back after the harness's Write, refused or not.
        int snap = write.IndexOf("var userStaged = pending.Select(", StringComparison.Ordinal);
        int commit = write.IndexOf("Commit();", StringComparison.Ordinal);
        int restore = write.IndexOf("pending.AddRange(userStaged);", StringComparison.Ordinal);
        Assert.True(snap >= 0 && snap < commit && commit < restore);
        Assert.Equal(1, write.Split("pending.AddRange(userStaged);").Length - 1);

        // After a reopen, the recorded edit counter is the one put-back compares: the panel is restored.
        var facts = new HarnessStudio.StudioFacts(new System.Collections.Generic.Dictionary<string, string?>(),
                                                  new System.Collections.Generic.Dictionary<string, string>(),
                                                  true, 7, 7, false, false, false);
        Assert.Equal("restore", HarnessStudio.PlanPutBack(facts).Panel);
        Assert.Equal("changed", HarnessStudio.PlanPutBack(facts with { EditVersionLast = 3 }).Panel);
    }

    private static string Gui([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "Proteus", "Gui");

    private static string Body(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        return "";
    }
}
