using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Gui;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// A tool, not a check: a .pmp in the temp folder for looking at the ears' switch in game on a Miqo'te woman: the game's
/// Midlander hairstyle ported to her with both lines, by the code the Studio runs.
/// </summary>
public sealed class HairEarsSwitchPackLocalTests(ITestOutputHelper o)
{
    /// <summary>The hairstyle ported, and to be worn.</summary>
    private const int Ported = 118;

    [LocalDataFact(LocalData.GameData)]
    [Trait("Suite", "Diagnostic")]
    [Trait("Speed", "Slow")]
    public void Build_switch_pack()
    {
        var game = HairPortLocalTests.Load();
        string source = HairPortPlan.HairPath(201, Ported);
        // A garment for a part switch, one the character does not wear.
        string top = Enumerable.Range(300, 100).Select(e => $"chara/equipment/e{e:D4}/model/c0201e{e:D4}_top.mdl").First(p => game.File(p) != null);
        // A group before ours whose default is its second option: a shifted selection shows.
        string before = HairPortFixtures.Group("Before", "Single", ("First", []), ("Second", []))
            .Replace("\"DefaultSettings\":0", "\"DefaultSettings\":1");
        using var mod = new HairPortFixtures.Mod($"[{before}]", new Dictionary<string, string> { [source] = "hair.mdl", [top] = "top.mdl" });
        mod.Put("hair.mdl", game.File(source)!);
        mod.Put("top.mdl", game.File(top)!);

        var plan = HairPortPanel.PlanByHand(mod.Root, source, new Dictionary<ushort, HairLines> { [801] = HairLines.Both }, game.Pbd,
                                            p => game.File(p), default, null);
        Assert.Empty(plan.Refused);
        var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
        Assert.True(saved.Ok && saved.Switch is { Written: true }, saved.Message);

        string title = $"QA ears switch {DateTime.Now:MMdd-HHmmss}", pmp = Path.Combine(Path.GetTempPath(), title + ".pmp");
        CrossSexFixtures.EditMeta(mod, j =>
        {
            j["Name"] = title;
            j["Identifier"] = Guid.NewGuid().ToString();
            j["Author"] = "Proteus QA";
            j["Description"] = "Test pack, safe to delete.";
        });
        // The harness writes saved settings only for mods with a sidecar.
        mod.Put("Proteus/metadata.json", "{}"u8.ToArray());
        ZipFile.CreateFromDirectory(mod.Root, pmp);
        o.WriteLine(pmp);
        o.WriteLine(top);
        o.WriteLine(JsonNode.Parse(mod.Manifest)!["Groups"]!.ToJsonString());
    }
}
