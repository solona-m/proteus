extern alias RefitCli;

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
using RefitProgram = RefitCli::Proteus.Refit.Program;
using StainList = RefitCli::Proteus.Refit.StainList;

namespace Proteus.Tests;

/// <summary><c>--stains</c> on the owner's game install (skipped elsewhere).</summary>
[Trait("Speed", "Slow")]   // three opens of the game data, ~5 s
public sealed class StainsLocalTests(ITestOutputHelper output) : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("proteus-stains-local-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
    }

    // [AC-kan-41-glb-dye-masks-7] [AC-kan-41-glb-dye-masks-8]
    [LocalDataFact(LocalData.GameData)]
    public void StainsLocal_RealInstall()
    {
        byte[] Extract(string name)
        {
            string path = Path.Combine(dir, name);
            var o = new StringWriter(); var e = new StringWriter();
            int code = RefitProgram.Dispatch(["--stains", "--game", LocalData.Path(LocalData.GameData), "--out", path], o, e);
            Assert.True(code == 0, o + e.ToString());
            output.WriteLine(o.ToString().Trim());
            return File.ReadAllBytes(path);
        }
        var bytes = Extract("a.json");
        var json = JsonDocument.Parse(bytes).RootElement;
        Assert.True(json.GetArrayLength() >= 100, $"{json.GetArrayLength()} dyes");
        var ids = json.EnumerateArray().Select(e => e.GetProperty("id").GetUInt32()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        var red = json.EnumerateArray().Single(e => e.GetProperty("name").GetProperty("en").GetString() == "Dalamud Red");
        var (r, g, b) = RefitCli::Proteus.Refit.Glb.GlbDye.DefaultDyeSrgb;
        Assert.Equal($"#{r:x2}{g:x2}{b:x2}", red.GetProperty("rgb").GetString());
        foreach (var e in json.EnumerateArray())
            foreach (var n in e.GetProperty("name").EnumerateObject())
                Assert.Null(StainList.NameProblem(n.Value.GetString()!));
        Assert.Empty(StainListTests.StainProblems(json));

        // Shade order, as the sheet gives it.
        var sheet = new Lumina.GameData(LocalData.Path(LocalData.GameData))
            .GetExcelSheet<Lumina.Excel.Sheets.Stain>(Lumina.Data.Language.English)!;
        var expected = sheet.Where(s => s.RowId > 0 && (s.Color & 0xFFFFFF) != 0 && s.Name.ExtractText().Length > 0)
                            .OrderBy(s => s.Shade).ThenBy(s => s.SubOrder).ThenBy(s => s.RowId).Select(s => s.RowId).ToList();
        Assert.Equal(expected, ids);
        Assert.Equal(bytes, Extract("b.json"));
    }
}
