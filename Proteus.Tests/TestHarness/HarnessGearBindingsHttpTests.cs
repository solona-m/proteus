using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.Services;
using Proteus.TestHarness;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests.TestHarness;

/// <summary>The gear-binding routes over HTTP (D16): the view's shape, name opt-in, validation and the stop gate.</summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessGearBindingsHttpTests : IDisposable
{
    private readonly HarnessFixture fx = new();
    private readonly GearHarnessRig rig;

    public HarnessGearBindingsHttpTests()
    {
        rig = new GearHarnessRig(fx);
        fx.AddMod("M");
        fx.Names.Add("Secret Shorts", NameKind.Character);
    }

    public void Dispose() => fx.Dispose();

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    private async Task<(int Status, string? Code)> Act(string json)
    {
        var (status, body) = await fx.Post("/actions/gear-binding", json);
        return (status, status == 200 ? null : Code(body));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-68")]
    public async Task Get_view_shape_and_names_only_with_names_1_scrubbed()
    {
        rig.R.Port.Mod("N", ("G", ["on", "off"], ["on"]));
        rig.R.Port.Set("N", true, 1);
        rig.R.Bind(Shorts, true, Mod("M", true, 5, ("G1", ["b"])));
        rig.PlayerWears("Legs", Shorts.ItemId);

        var (status, view) = await fx.Get("/bindings/gear");
        Assert.Equal(200, status);
        Assert.True(view.GetProperty("enabled").GetBoolean());
        Assert.True(view.GetProperty("effectiveEnabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("sessionOverride").ValueKind);
        Assert.Equal("running", view.GetProperty("mode").GetString());
        Assert.Equal(64, view.GetProperty("storeSha256").GetString()!.Length);
        Assert.False(view.GetProperty("snapshot").GetBoolean());
        Assert.Equal(0, view.GetProperty("snapshotLedger").GetInt32());
        Assert.False(view.GetProperty("releaseOwed").GetBoolean());
        Assert.Equal(0, view.GetProperty("quiescedKeys").GetArrayLength());

        var binding = view.GetProperty("bindings")[0];
        Assert.Equal(("Legs", Shorts.ItemId), (binding.GetProperty("slot").GetString(), binding.GetProperty("item").GetUInt64()));
        Assert.True(binding.GetProperty("worn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, binding.GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, binding.GetProperty("mods").ValueKind);
        Assert.Equal(1, binding.GetProperty("modCount").GetInt32());

        // The ledger: M explicit with its written groups, N implicit with none.
        var ledger = view.GetProperty("ledger").EnumerateArray().ToList();
        Assert.Equal(2, ledger.Count);
        Assert.All(ledger, e => Assert.Equal(JsonValueKind.Null, e.GetProperty("mod").ValueKind));
        var explicitEntry = Assert.Single(ledger, e => e.GetProperty("kind").GetString() == "explicit");
        Assert.Contains("G1", explicitEntry.GetProperty("writtenGroups").EnumerateArray().Select(g => g.GetString()));
        Assert.Equal(5, explicitEntry.GetProperty("written").GetProperty("priority").GetInt32());
        Assert.All(ledger, e => Assert.False(e.GetProperty("turnsOff").GetBoolean()));   // put on: what was before is known
        var implicitEntry = Assert.Single(ledger, e => e.GetProperty("kind").GetString() == "implicit");
        Assert.Equal(0, implicitEntry.GetProperty("writtenGroups").GetArrayLength());
        Assert.False(implicitEntry.GetProperty("written").GetProperty("enabled").GetBoolean());
        var steps = view.GetProperty("lastDecision").GetProperty("steps");
        Assert.True(steps.GetArrayLength() >= 1);

        // Names only with names=1, scrubbed.
        var (_, named) = await fx.Get("/bindings/gear?names=1");
        var name = named.GetProperty("bindings")[0].GetProperty("name").GetString()!;
        Assert.DoesNotContain("Secret Shorts", name);
        Assert.Contains("M", named.GetProperty("ledger").EnumerateArray().Select(e => e.GetProperty("mod").GetString()));

        // Off while recording: the snapshot keeps the ledger, the live ledger and worn list are emptied.
        Assert.Equal(200, (await Act("""{"enabled":false}""")).Status);
        rig.Ticks();
        var (_, off) = await fx.Get("/bindings/gear");
        Assert.True(off.GetProperty("snapshot").GetBoolean());
        Assert.Equal(2, off.GetProperty("snapshotLedger").GetInt32());
        Assert.Equal(0, off.GetProperty("ledger").GetArrayLength());
        Assert.Equal(0, off.GetProperty("worn").GetArrayLength());
        Assert.False(off.GetProperty("effectiveEnabled").GetBoolean());
        Assert.False(off.GetProperty("sessionOverride").GetBoolean());

        // /state shows the session's gear block.
        var (_, state) = await fx.Get("/state");
        var gear = state.GetProperty("harnessChanges").GetProperty("binding").GetProperty("gear");
        Assert.False(gear.GetProperty("sessionOverride").GetBoolean());

        Assert.Equal(400, (await fx.Get("/bindings/gear?names=yes")).Status);
        Assert.Equal(400, (await fx.Get("/bindings/gear?mod=M")).Status);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public async Task Get_view_answers_503_when_glamourer_is_unreadable()
    {
        fx.Game.GlamourerUp = false;
        var (status, body) = await fx.Get("/bindings/gear");
        Assert.Equal((503, "glamourer-unavailable"), (status, Code(body)));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public async Task Action_validation()
    {
        Assert.Equal((400, "invalid-field"), await Act("{}"));
        Assert.Equal((400, "invalid-field"), await Act("""{"enabled":true,"unbind":"Legs"}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"enabled":"yes"}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"unbind":"Glasses"}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"bind":{"slot":"Legs"}}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"bind":{"slot":"Legs","mods":"M"}}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"bind":{"slot":"Legs","mods":["..\\x"]}}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"bind":{"slot":"Legs","mods":["M"],"extra":1}}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"bind":{"slot":"Legs","mods":["M"],"switchOffOthers":1}}"""));
        Assert.Equal((400, "invalid-field"), await Act("""{"other":true}"""));
        Assert.Equal((404, "mod-not-found"), await Act("""{"bind":{"slot":"Legs","mods":["Missing"]}}"""));
        Assert.False(fx.Changes.Bindings.HasSession);

        Assert.Equal((200, null), await Act("""{"bind":{"slot":"legs","mods":["m"]}}"""));
        Assert.Equal(1, rig.H.SessionBindings);
        Assert.Contains(rig.R.Store.All, b => b.Session && b.Slot == "Legs" && b.Mods.Single().ModDirectory == "M");
        Assert.Equal((200, null), await Act("""{"unbind":"Legs"}"""));
        Assert.Equal((409, "not-session"), await Act("""{"unbind":"Legs"}"""));
        Assert.Equal((200, null), await Act("""{"bind":{"slot":"Legs","switchOffOthers":true}}"""));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public async Task Action_refused_while_stopping_or_busy()
    {
        fx.Changes.ApplySettling = true;
        Assert.Equal((409, "busy"), await Act("""{"enabled":true}"""));
        fx.Changes.ApplySettling = false;
        rig.Trigger();
        Assert.Equal((409, "busy"), await Act("""{"bind":{"slot":"Legs","mods":["M"]}}"""));
        rig.Ticks();

        fx.Changes.BeginStop();
        Assert.Equal((503, "harness-stopping"), await Act("""{"enabled":true}"""));
        Assert.False(fx.Changes.Bindings.HasSession);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public async Task Put_back_answer_carries_gearBinding()
    {
        Assert.Equal((200, null), await Act("""{"enabled":false}"""));
        var (status, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
        var g = body.GetProperty("gearBinding");
        Assert.Equal("restored", g.GetProperty("override").GetString());
        Assert.True(g.GetProperty("quiesced").GetBoolean());
        Assert.Equal("armed", g.GetProperty("release").GetString());
        Assert.Equal(0, g.GetProperty("sessionBindings").GetInt32());
        Assert.False(g.GetProperty("rolledBack").GetBoolean());

        rig.Ticks();   // the release work
        var (_, idle) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("none", idle.GetProperty("gearBinding").GetProperty("release").GetString());
        Assert.False(idle.GetProperty("gearBinding").GetProperty("quiesced").GetBoolean());
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Routes_are_documented()
    {
        Assert.Contains(("GET", "/bindings/gear"), HarnessRouter.Routes);
        Assert.Contains(("POST", "/actions/gear-binding"), HarnessRouter.Routes);
        string doc = File.ReadAllText(Path.Combine(Root(), "docs", "agent-rules", "adversarial-qa.md"));
        foreach (var s in new[]
                 {
                     "`GET /bindings/gear", "`POST /actions/gear-binding", "stored-binding", "not-session", "slot-empty",
                     "gear-binding-driven", "gearBinding", "snapshotLedger", "releaseOwed", "absorbed-put-back",
                 })
            Assert.True(doc.Contains(s, StringComparison.Ordinal), $"adversarial-qa.md must mention '{s}'");
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string self = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(self)!, "..", ".."));
}
