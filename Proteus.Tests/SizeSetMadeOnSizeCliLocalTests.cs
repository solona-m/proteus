extern alias RefitCli;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using Data = Proteus.Tests.SizeSetBatchData;

namespace Proteus.Tests;

/// <summary>
/// --made-on-size refused before anything runs: the CLI checks the size against the "Made on" body's own sizes and
/// leaves the work copy exactly as it was. No size set runs, so no fixture.
/// </summary>
public class SizeSetMadeOnSizeCliLocalTests
{
    private static string[] Args(string copy, string modsRoot, string madeOn, string size)
        => ["--size-set", copy, "--bodies", "rue", "--mods-root", modsRoot, "--game", LocalData.Path(LocalData.GameData),
            "--uvmaps", LocalData.Path(LocalData.UvMaps), "--made-on", madeOn, "--made-on-size", size];

    private static void Unchanged(string copy, System.Collections.Generic.Dictionary<string, byte[]> before)
    {
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(copy, "*", SearchOption.AllDirectories).Order());
        Assert.All(before, f => Assert.Equal(f.Value, File.ReadAllBytes(f.Key)));
        Assert.True(PenumbraModMeta.IsLegacyFolder(copy));
    }

    [LocalDataFact(Data.BeltsPack, Data.Bibo, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-made-on-size-3")]
    [Trait("Plan", "EDGE-refit-made-on-size-11")]
    public void Cli_unknown_made_on_size_is_a_usage_error_and_writes_nothing() // [AC-refit-made-on-size-3] [EDGE-refit-made-on-size-11]
    {
        string copy = Data.UnpackedPack(Data.BeltsPack);
        string modsRoot = Data.ModsRootWith(Data.Bibo);
        try
        {
            var before = Directory.GetFiles(copy, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
            foreach (string size in new[] { "XL", "Rue S" })
            {
                var err = new StringWriter();
                var stdout = new StringWriter();
                Assert.Equal(2, RefitCli::Proteus.Refit.Program.Dispatch(Args(copy, modsRoot, Data.Folder(Data.Bibo), size),
                                                                         stdout, err));
                Assert.Contains($"--made-on-size {size}", err.ToString());
                Assert.Contains("Bibo+", err.ToString());
                Assert.Contains("S, M, L", err.ToString());
                Assert.Equal("", stdout.ToString());
                Unchanged(copy, before);
            }
        }
        finally
        {
            Data.Delete(copy);
            Data.DeleteModsRoot(modsRoot);
        }
    }

    [LocalDataFact(Data.BeltsPack, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-refit-made-on-size-12")]
    public void Cli_made_on_size_with_a_non_body_keeps_the_refusal() // [EDGE-refit-made-on-size-12]
    {
        string modsRoot = Data.NewCopy();
        string outfit = Path.Combine(modsRoot, "Outfit");
        Directory.CreateDirectory(outfit);
        File.WriteAllText(Path.Combine(outfit, PenumbraModMeta.MetaFile), "{ \"FileVersion\": 3, \"Name\": \"Outfit\" }");
        string copy = Data.UnpackedPack(Data.BeltsPack);
        try
        {
            var before = Directory.GetFiles(copy, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
            var stdout = new StringWriter();
            Assert.Equal(1, RefitCli::Proteus.Refit.Program.Dispatch(Args(copy, modsRoot, "Outfit", "S"), stdout, TextWriter.Null));
            var report = JsonNode.Parse(stdout.ToString())!;
            Assert.Equal("made-on-not-a-body", (string?)report["refusalCode"]);
            Assert.Equal("S", (string?)report["madeOnSize"]);
            Unchanged(copy, before);
        }
        finally
        {
            Data.Delete(copy);
            Data.Delete(modsRoot);
        }
    }

    [LocalDataFact(Data.BeltsPack, Data.Tbse, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-refit-made-on-size-13")]
    public void Cli_made_on_size_on_a_body_without_named_sizes_is_a_usage_error() // [EDGE-refit-made-on-size-13]
    {
        string copy = Data.UnpackedPack(Data.BeltsPack);
        string modsRoot = Data.ModsRootWith(Data.Tbse);
        try
        {
            var err = new StringWriter();
            Assert.Equal(2, RefitCli::Proteus.Refit.Program.Dispatch(Args(copy, modsRoot, Data.Folder(Data.Tbse), "S"),
                                                                     TextWriter.Null, err));
            Assert.Contains("no named sizes", err.ToString());
        }
        finally
        {
            Data.Delete(copy);
            Data.DeleteModsRoot(modsRoot);
        }
    }
}
