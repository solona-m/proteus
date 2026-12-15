using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// <c>POST /actions/studio-accessory</c> over the real server with a scripted Studio: the body, the session, the
/// Studio's refusals, the job's answer — and that the mod it makes is kept, never put back (as install-mod's).
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessStudioAccessoryTests : IDisposable
{
    private readonly HarnessFixture f = new(HarnessFixture.FastTimings with
    {
        InstallPoll = TimeSpan.FromMilliseconds(20), InstallWait = TimeSpan.FromMilliseconds(2000),
    });
    private readonly FakeStudio studio;

    public HarnessStudioAccessoryTests()
    {
        studio = f.Game.UseStudio();
        f.AddMod();
    }

    public void Dispose() => f.Dispose();

    private Task<(int Status, JsonElement Body)> Open()
        => f.Post("/actions/studio-open", """{"mod":"outfit","model":"chara/model/top.mdl"}""");

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    private static StudioAccessoryResult Saved(string code = "")
        => new(code, code.Length > 0 ? "refused" : "", code.Length > 0 ? "" : "Belt (Outfit)", code.Length > 0 ? "" : "Belt (Outfit)",
               code.Length > 0 ? [] : [new StudioFile("meta.json", "aa"), new StudioFile("Proteus/metadata.json", "bb")],
               ["0201"], ["1.3"], 1, 0, 0, false, Registered: code.Length == 0, Parts: ["1.1"],
               Materials: code.Length > 0 ? [] : [new StudioAccessoryMaterial("/mt_a.mtrl", "chara/equipment/e6255/material/v0001/mt_a.mtrl", "mod")],
               OwnedTextures: code.Length > 0 ? [] : ["chara/equipment/e6255/texture/n_pacc01234567.tex"],
               ResultLine: code.Length > 0 ? null : "Saved as the accessory mod \"Belt (Outfit)\".");

    public static TheoryData<string, string> BadBodies => new()
    {
        { "{}", "parts" },
        { """{"parts":[]}""", "parts" },
        { """{"parts":["1.1","1.1"]}""", "repeat" },
        { """{"parts":[1]}""", "parts" },
        { """{"parts":["1.1"],"name":3}""", "name" },
        { """{"parts":["1.1"],"name":"%%"}""".Replace("%%", new string('x', 129)), "at most" },
        { """{"parts":["1.1"],"other":true}""", "other" },
    };

    [Theory]
    [MemberData(nameof(BadBodies))]
    [Trait("Plan", "AC-parts-accessory-10")]
    public async Task Route_validates_the_body(string json, string says)
    {
        await Open();
        var (status, body) = await f.Post("/actions/studio-accessory", json);
        Assert.Equal(400, status);
        Assert.Equal("invalid-field", Code(body));
        Assert.Contains(says, body.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(studio.Accessories);
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-10")]
    public async Task Without_a_session_refuses()
    {
        var (status, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        Assert.Equal(409, status);
        Assert.Equal("no-studio-session", Code(body));
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-10")]
    [Trait("Plan", "EDGE-parts-accessory-38")]
    public async Task Route_validates_and_answers()
    {
        await Open();
        studio.AccessoryResult = Saved();
        var (status, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1","1.3"],"name":"Belt"}""");
        Assert.Equal(202, status);

        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("studio-accessory", job.GetProperty("kind").GetString());
        Assert.Equal("Belt (Outfit)", job.GetProperty("modDir").GetString());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind);
        var result = job.GetProperty("result");
        Assert.True(result.GetProperty("registered").GetBoolean());
        Assert.True(result.GetProperty("kept").GetBoolean());
        Assert.Equal(2, result.GetProperty("files").GetArrayLength());
        Assert.Equal("aa", result.GetProperty("files")[0].GetProperty("sha256").GetString());
        Assert.Equal(["1.3"], result.GetProperty("skinLeftOut").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("saved", result.GetProperty("summary").GetString());
        Assert.Equal(["1.1"], result.GetProperty("parts").EnumerateArray().Select(e => e.GetString()));
        var material = Assert.Single(result.GetProperty("materials").EnumerateArray());
        Assert.Equal("mod", material.GetProperty("from").GetString());
        Assert.True(Assert.Single(result.GetProperty("textures").EnumerateArray()).GetProperty("owned").GetBoolean());
        var counts = result.GetProperty("textureCounts");
        Assert.Equal((1, 1, 0), (counts.GetProperty("copied").GetInt32(), counts.GetProperty("game").GetInt32(), counts.GetProperty("missing").GetInt32()));
        Assert.Contains("Belt (Outfit)", result.GetProperty("resultLine").GetString());

        var (req, session) = Assert.Single(studio.Accessories);
        Assert.Equal(["1.1", "1.3"], req.Parts);
        Assert.Equal("Belt", req.Name);
        Assert.Equal("Outfit", session.ModDir);
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-7")]
    public async Task A_writer_refusal_fails_the_job_with_its_code()
    {
        await Open();
        studio.AccessoryResult = Saved("material-missing");
        var (_, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("material-missing", job.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("refused", job.GetProperty("result").GetProperty("summary").GetString());
        Assert.False(job.GetProperty("result").GetProperty("registered").GetBoolean());
    }

    [Theory]
    [InlineData(409, "studio-busy")]
    [InlineData(409, "only-skin")]
    [InlineData(404, "unknown-part")]
    [InlineData(409, "not-gear")]
    [Trait("Plan", "EDGE-parts-accessory-13")]
    [Trait("Plan", "AC-parts-accessory-6")]
    public async Task Unsaved_edit_refuses_studio_busy_and_other_studio_refusals(int code, string reason)
    {
        await Open();
        studio.AccessoryRefusal = new StudioRefusal(code, reason, "no");
        var (status, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        Assert.Equal(code, status);
        Assert.Equal(reason, Code(body));
        Assert.Null(f.Jobs.Find("x"));
        // The job slot was released: the next job may run.
        studio.AccessoryRefusal = null;
        studio.AccessoryResult = Saved();
        var (again, _) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        Assert.Equal(202, again);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-32")]
    public async Task Answer_has_no_absolute_paths()
    {
        await Open();
        studio.AccessoryResult = Saved();
        var (_, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        string raw = job.GetRawText();
        Assert.DoesNotContain(":\\\\", raw);
        Assert.DoesNotContain(f.Temp.Path.Replace("\\", "\\\\"), raw);
        foreach (var file in job.GetProperty("result").GetProperty("files").EnumerateArray())
            Assert.False(Path.IsPathRooted(file.GetProperty("file").GetString()));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-25")]
    [Trait("Plan", "EDGE-parts-accessory-33")]
    public async Task PutBack_leaves_accessory_mods()
    {
        await Open();
        studio.AccessoryResult = Saved();
        var (_, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.False(job.GetProperty("result").GetProperty("enabled").GetBoolean());   // filed, never switched on
        var leftovers = f.Changes.Leftovers();

        var (status, report) = await f.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
        Assert.DoesNotContain("Belt (Outfit)", report.GetRawText());
        Assert.DoesNotContain("accessor", leftovers);
        Assert.False(report.TryGetProperty("accessories", out _));
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-10")]
    public async Task Another_save_started_meanwhile_fails_the_job()
    {
        await Open();
        var (_, body) = await f.Post("/actions/studio-accessory", """{"parts":["1.1"]}""");
        studio.AccessoryRun++;   // the panel started another save: this job's result is no longer the latest
        var job = await f.WaitJob(body.GetProperty("job").GetString()!);
        Assert.Equal("studio-changed", job.GetProperty("error").GetProperty("code").GetString());
    }
}
