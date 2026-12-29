using Newtonsoft.Json;
using Proteus;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The settings text the background writer puts in Proteus.json must be what Dalamud's own SavePluginConfig writes
/// (its <c>SerializeConfig</c> is internal) and must load back the way Dalamud's <c>LoadForType</c> reads it.
/// </summary>
public class ConfigJsonTests
{
    private static Configuration Populated()
    {
        var c = new Configuration();
        c.Migrate();
        c.AutoRedraw = !c.AutoRedraw;
        return c;
    }

    // [AC-stutter-fixes-8]
    [Fact]
    [Trait("Plan", "AC-stutter-fixes-8")]
    public void MatchesDalamudSettings()
    {
        var json = ConfigJson.Serialize(Populated());
        Assert.Contains("\n", json);                                     // indented
        Assert.Contains("\"$type\": \"Proteus.Configuration, Proteus\"", json);  // objects typed, simple assembly name
        Assert.Equal(TypeNameHandling.Objects, ConfigJson.Settings.TypeNameHandling);
        Assert.Equal(TypeNameAssemblyFormatHandling.Simple, ConfigJson.Settings.TypeNameAssemblyFormatHandling);
    }

    // [EDGE-stutter-fixes-30]
    [Fact]
    [Trait("Plan", "EDGE-stutter-fixes-30")]
    public void RoundTripsUnderLoadForTypeAndTypedLoad()
    {
        var json = ConfigJson.Serialize(Populated());

        // LoadForType: DeserializeObject<T> with no type handling.
        var plain = JsonConvert.DeserializeObject<Configuration>(json);
        Assert.NotNull(plain);
        Assert.Equal(json, ConfigJson.Serialize(plain!));

        // The typed load.
        var typed = JsonConvert.DeserializeObject<Configuration>(json, ConfigJson.Settings);
        Assert.NotNull(typed);
        Assert.Equal(json, ConfigJson.Serialize(typed!));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public void An_auto_refit_preference_reads_back_whole_with_no_type_looked_up()
    {
        var pref = new AutoRefitPreference { CollectionName = "Me" };
        pref.SwitchedOn.Add("Outfit|Size");
        pref.Before["Outfit|Size"] = ["Small"];
        string json = ConfigJson.Serialize(pref);
        Assert.Equal(json, ConfigJson.Serialize(ConfigJson.Read<AutoRefitPreference>(json)!));
        // A type this process can't find by name, as the game's other copy of the plugin is.
        string elsewhere = json.Replace("Proteus.AutoRefitPreference, Proteus", "Proteus.AutoRefitPreference, Elsewhere");
        Assert.Equal(json, ConfigJson.Serialize(ConfigJson.Read<AutoRefitPreference>(elsewhere)!));
        Assert.Contains("ConfigJson.Read<AutoRefitPreference>(json)",
                        SourceText.Method("Proteus/TestHarness/GameHarnessAdapter.cs", "public bool RestoreAutoRefitPreference("));
    }
}
