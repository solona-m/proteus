extern alias RefitCli;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NSubstitute;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The refit CLI's <c>--tune</c> (every <see cref="BodyRetarget.Tuning"/> knob by name, on single refits and the size set)
/// and the size set's <c>--remake</c>.
/// </summary>
public sealed class RefitTuneParseTests : IDisposable
{
    private readonly string work = Path.Combine(Path.GetTempPath(), "proteus-tune-" + Guid.NewGuid().ToString("N"));
    private readonly string modsRoot, game, plugin, mod;

    public RefitTuneParseTests()
    {
        modsRoot = Path.Combine(work, "penumbra");
        game = Path.Combine(work, "sqpack");
        plugin = Path.Combine(work, "plugin");
        mod = Path.Combine(work, "hair");
        Directory.CreateDirectory(modsRoot);
        Directory.CreateDirectory(Path.Combine(game, "ffxiv"));
        Directory.CreateDirectory(Path.Combine(plugin, "uvmaps"));
        foreach (string name in UvMapFiles.WomenMaps)
            File.WriteAllBytes(Path.Combine(plugin, "uvmaps", name), [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0]);
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, PenumbraModMeta.MetaFile), """
            { "FileVersion": 4, "Name": "Hair", "DefaultData": { "Files": {
              "chara/human/c0201/obj/hair/h0101/model/c0201h0101_hir.mdl": "hair.mdl" }, "FileSwaps": {}, "Manipulations": [] },
              "Groups": [] }
            """);
    }

    public void Dispose()
    {
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
    }

    private static (int Exit, string Out, string Err) Cli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private string[] SizeSet(params string[] more)
        => ["--size-set", mod, "--bodies", "rue", "--mods-root", modsRoot, "--game", game, "--uvmaps", plugin, .. more];

    /// <summary>Every switch of <see cref="BodyRetarget.Tuning"/>: its constructor's bool parameters.</summary>
    private static string[] Knobs()
        => typeof(BodyRetarget.Tuning).GetConstructors().Single(c => c.GetParameters().Length > 1).GetParameters()
            .Where(p => p.ParameterType == typeof(bool)).Select(p => p.Name!).ToArray();

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-9")]
    [Trait("Plan", "AC-laid-on-snapped-6")]
    public void Every_tuning_knob_is_accepted()
    {
        // [AC-slay-ride-bust-clip-9] Each knob by name turns that switch on and no other; several at once, comma-separated
        // with spaces, turn on each.
        var knobs = Knobs();
        foreach (string present in new[] { "NoLaidOnHold", "NoAuthoredThroughHold", "NoRootedCrossing", "NoRootedCoverMargin", "NoLaidOnSpreadGuard", "LaidOnSnapped" })
            Assert.Contains(present, knobs);
        // The experiment's knobs are gone (the rules they switched were kept or dropped for good).
        foreach (string gone in new[] { "NoRootedCoverLift", "NoLaidOnSettleGuard", "NoLaidOnRelaxGuard", "TempLayerFloorM1",
                                        "TempLayerFloorM1a", "TempLayerFloorM1r", "TempLayerFloorM1rp", "TempLayerFloorM1rf" })
            Assert.DoesNotContain(gone, knobs);
        var none = RetargetInputs.ParseTune(null);
        Assert.Equal(new BodyRetarget.Tuning(), none);
        foreach (string knob in knobs)
        {
            var tuned = RetargetInputs.ParseTune(knob);
            foreach (var p in typeof(BodyRetarget.Tuning).GetProperties().Where(p => p.PropertyType == typeof(bool)))
                Assert.Equal(p.Name == knob, (bool)p.GetValue(tuned)!);
        }
        var two = RetargetInputs.ParseTune(" NoLaidOnHold , NoRootedCrossing ");
        Assert.True(two.NoLaidOnHold && two.NoRootedCrossing && !two.NoRootedCoverMargin);
    }

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-10")]
    public void Size_set_takes_tune_and_remake()
    {
        // [AC-slay-ride-bust-clip-10] --tune and --remake on the size set: accepted, the run goes ahead.
        var (exit, stdout, stderr) = Cli(SizeSet("--tune", "NoLaidOnHold,NoRootedCoverMargin", "--remake"));
        Assert.True(exit == 0, stderr);
        Assert.Null(JsonNode.Parse(stdout)!["refusal"]);
    }

    [Theory]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-23")]
    [InlineData("Bogus")]
    [InlineData("NoLaidOnHold,nolaidonhold")]
    [InlineData("WorstMove")]
    [InlineData("NoRootedCoverLift")]
    [InlineData("TempLayerFloorM1rp")]
    public void Size_set_refuses_an_unknown_knob(string tune)
    {
        // [EDGE-slay-ride-bust-clip-23] A name that is no switch (case counts; a number is no switch): a usage error, exit
        // 2, nothing written and the knob named.
        string before = string.Join("|", Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories).Order());
        var (exit, stdout, stderr) = Cli(SizeSet("--tune", tune));
        Assert.Equal(2, exit);
        Assert.Equal("", stdout);
        Assert.Contains("--tune", stderr);
        Assert.Equal(before, string.Join("|", Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories).Order()));
        Assert.Throws<ArgumentException>(() => RetargetInputs.ParseTune(tune));
    }

    [Theory]
    [Trait("Plan", "AC-slay-ride-bust-clip-10")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-18")]
    [InlineData(false)]
    [InlineData(true)]
    public void Remake_reaches_the_size_set_request(bool remake)
    {
        // [AC-slay-ride-bust-clip-10] [EDGE-slay-ride-bust-clip-18] The batch hands Remake to the Studio's own size set
        // request (SizeSetRefit.Request.Remake), which remakes sizes already there; left off, it is false, as before.
        var inputs = new SizeSetBatch.Inputs(mod, modsRoot, ["rue"], Men: false, Ends: false, _ => null, null,
                                             Substitute.For<Dalamud.Plugin.Services.IPluginLog>(), Remake: remake);
        Assert.Equal(remake, SizeSetBatch.Request(inputs, ["rue"], []).Remake);
        Assert.False(new SizeSetBatch.Inputs(mod, modsRoot, ["rue"], false, false, _ => null, null,
                                             Substitute.For<Dalamud.Plugin.Services.IPluginLog>()).Remake);
    }
}
