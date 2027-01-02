using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Proteus.Interop;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Copy Logs' settings file: what it prints, and what it must never print — it is posted publicly. The privacy tests fill
/// every string of a model with a marker naming its property and compare what came out with the reviewed list here, so a new
/// string setting fails until someone has looked at it.
/// </summary>
public class SettingsReportTests(ITestOutputHelper output)
{
    private static readonly string NL = Environment.NewLine;

    // ---- markers ----

    private static string Mark(MemberInfo p, string part = "") => $"<<{p.DeclaringType!.Name}.{p.Name}{part}>>";

    private static object? Fill(Type t, string marker, Stack<Type> path)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(string)) return marker;
        if (t == typeof(bool)) return true;
        if (t == typeof(Guid)) return Guid.Parse("11111111-2222-3333-4444-555555555555");
        if (t == typeof(DateTime)) return new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        if (t.IsEnum) return Enum.GetValues(t).GetValue(0);
        if (t.IsPrimitive) return Convert.ChangeType(1, t);
        if (t.IsArray)
        {
            var array = Array.CreateInstance(t.GetElementType()!, 1);
            array.SetValue(Fill(t.GetElementType()!, marker, path), 0);
            return array;
        }
        if (t.IsGenericType && typeof(IDictionary).IsAssignableFrom(t))
        {
            var map = (IDictionary)Activator.CreateInstance(t)!;
            var (key, value) = (t.GetGenericArguments()[0], t.GetGenericArguments()[1]);
            map.Add(Fill(key, marker.Replace(">>", "#key>>"), path)!, Fill(value, marker, path));
            return map;
        }
        if (t.IsGenericType && typeof(IEnumerable).IsAssignableFrom(t))
        {
            var item = t.GetGenericArguments()[0];
            var list = Activator.CreateInstance(t)!;
            t.GetMethod("Add", [item])!.Invoke(list, [Fill(item, marker, path)]);
            return list;
        }
        if (path.Contains(t)) return null;   // a type holding itself
        path.Push(t);
        var made = t.IsValueType ? Activator.CreateInstance(t)! : Activator.CreateInstance(t, nonPublic: true)!;
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.CanWrite && p.GetIndexParameters().Length == 0) p.SetValue(made, Fill(p.PropertyType, Mark(p), path));
        path.Pop();
        return made;
    }

    private static T Filled<T>() => (T)Fill(typeof(T), "", new Stack<Type>())!;

    private static List<string> Markers(string text)
        => Regex.Matches(text, "<<([^>]+)>>").Select(m => m.Groups[1].Value).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToList();

    private void Reviewed(IEnumerable<string> expected, string text)
    {
        var printed = Markers(text);
        output.WriteLine(string.Join("\n", printed.Select(m => $"\"{m}\",")));
        Assert.Equal(expected.OrderBy(m => m, StringComparer.Ordinal), printed);
    }

    private static string ConfigReport(Configuration c) => SettingsReport.ConfigText(SettingsReport.ConfigJsonText(c));

    // ---- Proteus's own settings ----

    private static List<PropertyInfo> Settings()
        => typeof(Configuration).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<Newtonsoft.Json.JsonIgnoreAttribute>() == null).ToList();

    // [AC-copy-logs-settings-2]
    [Fact]
    public void Config_prints_every_property_but_the_listed_ones()
    {
        var lines = ConfigReport(Filled<Configuration>()).Split(NL);
        var settings = Settings();
        Assert.True(settings.Count > 50);
        foreach (var p in settings)
            Assert.True(lines.Any(l => l.StartsWith(p.Name + ":", StringComparison.Ordinal)) != SettingsReport.LeftOut.Contains(p.Name), p.Name);
        Assert.Empty(SettingsReport.LeftOut.Except(settings.Select(p => p.Name)));
    }

    // [AC-copy-logs-settings-2]
    [Fact]
    public void Every_setting_the_Settings_page_writes_is_printed()
    {
        var written = new[] { "SettingsTab", "BindingsTab", "GearBindingsSection", "AutoRefitPanel", "HairPortSettingsPanel", "HatCompatPanel",
                              "ShaderUpgradePanel", "VariantRepointPanel", "OldBiboSkinPanel", "ShowAccessoriesPanel" }
            .SelectMany(f => Regex.Matches(SourceText.Read($"Proteus/Gui/{f}.cs"), @"\bconfig\.([A-Z]\w+) = "))
            .Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(written.Count >= 25, $"only {written.Count} were found");
        Assert.Empty(written.Intersect(SettingsReport.LeftOut));
        Assert.Empty(written.Except(Settings().Select(p => p.Name)));
    }

    // [EDGE-copy-logs-settings-9] Mod folders, body, size, option and slot names, and collection ids. Never a path of the
    // user's, and never a collection's name.
    [Fact]
    public void String_settings_are_reviewed()
        => Reviewed(ReviewedConfiguration, ConfigReport(Filled<Configuration>()));

    private static readonly string[] ReviewedConfiguration =
    [
        "AutoRefitPreference.AuthorSwitchedOn", "AutoRefitPreference.AuthorSwitchedOn#key", "AutoRefitPreference.Before",
        "AutoRefitPreference.Before#key", "AutoRefitPreference.ChestBody", "AutoRefitPreference.Declined",
        "AutoRefitPreference.FeetBody", "AutoRefitPreference.HandsBody", "AutoRefitPreference.HeldBefore",
        "AutoRefitPreference.HeldBefore#key", "AutoRefitPreference.InheritedBefore", "AutoRefitPreference.LegacyBodyDir",
        "AutoRefitPreference.LegsBody", "AutoRefitPreference.NotRefitted", "AutoRefitPreference.PendingFill#key",
        "AutoRefitPreference.SwitchedOn", "BodySizeRef.Group", "BodySizeRef.Name", "BodySizeRef.Rel", "BodySizeRef.Section",
        "Configuration.AmbientOcclusionDisabledMods", "Configuration.AmbientOcclusionOverrides#key",
        "Configuration.AutoRefitByCollection#key", "Configuration.InjectedRingSlot", "Configuration.MenOverlayOffMods",
        "Configuration.OverlayModStackOrder", "Configuration.OverlayModStackOrder#key", "Configuration.OverlayStackOrder",
        "Configuration.OverlayStackOrder#key", "Configuration.RetargetBodyByPart", "Configuration.RetargetBodyByPart#key",
        "Configuration.RetargetBodyDir", "Configuration.RetargetSizesByBody", "Configuration.RetargetSizesByBody#key",
        "Configuration.SiblingSynthesis#key", "Configuration.SizeSetBodies",
    ];

    // [EDGE-copy-logs-settings-9] [AC-copy-logs-settings-7] Everything a mod's author wrote but their name and the presets.
    [Fact]
    public void String_fields_of_a_mods_metadata_are_reviewed()
        => Reviewed(ReviewedMetadata, SettingsReport.ProteusModsText([Mod(Filled<ProteusMetadata>())], true));

    private static readonly string[] ReviewedMetadata =
    [
        "ColorTableSubRowPreset.Diffuse", "ColorTableSubRowPreset.EmissiveColor", "ColorTableSubRowPreset.Matcap",
        "ColorTableSubRowPreset.Specular", "ContentAttributeGroup.Group", "ContentAttributeGroup.Options#key",
        "ContentAttributeGroup.Slot", "ContentEffect.GamePath", "ContentMaterialGate.Group", "ContentMaterialGate.Material",
        "ContentMaterialGate.Option", "ContentMaterialSource.File", "ContentMaterialSource.Group", "ContentMaterialSource.Option",
        "ContentOption.Name", "ContentOptionGroup.PenumbraGroupName", "ContentPiece.GateOption", "ContentPiece.MaterialGamePaths",
        "ContentPiece.MaterialGamePaths#key", "ContentPiece.MaterialOptions#key", "ContentPiece.Materials",
        "ContentPiece.Materials#key", "ContentPiece.Model", "ContentPiece.Models", "ContentPiece.Models#key", "ContentPiece.Slot",
        "ContentPiece.SurfaceId", "ContentPiece.TextureOptions#key", "ContentSkeleton.Group", "ContentSkeleton.Option",
        "ContentSkeleton.Slot", "GearSettingsPreset.Scroll", "GearSettingsPreset.Shader", "OverlayDescriptor.Diffuse",
        "OverlayDescriptor.Index", "OverlayDescriptor.Mask", "OverlayDescriptor.MaterialGamePaths", "OverlayDescriptor.Normal",
        "OverlayDescriptor.Scroll", "OverlayDescriptor.Shader", "OverlayDescriptor.SourceBodyType", "OverlayDescriptor.ToeCap",
        "OverlayOption.Name", "OverlayOptionGroup.PenumbraGroupName", "ProteusMetadata.ContentMaterials#key",
        "ProteusMetadata.Name", "ProteusMetadata.PieceGroupName",
    ];

    // [EDGE-copy-logs-settings-8]
    [Fact]
    public void A_deleted_collections_name_is_not_printed()
    {
        var c = new Configuration();
        c.AutoRefitByCollection["11111111-0000-0000-0000-000000000000"] = new AutoRefitPreference { CollectionName = "Jane's alt", ChestBody = "Rue" };
        var text = ConfigReport(c);
        Assert.DoesNotContain("Jane", text);
        Assert.Contains("11111111-0000-0000-0000-000000000000", text);
        Assert.Contains("Rue", text);
    }

    // [EDGE-copy-logs-settings-28]
    [Fact]
    public void Enum_settings_print_their_names()
    {
        var c = new Configuration();
        var value = Enum.GetValues<SiblingSynthesisMode>()[^1];
        c.SiblingSynthesis["SomeMod"] = value;
        Assert.Contains($"SomeMod: {value}", ConfigReport(c));
        Assert.DoesNotContain($"\"{value}\"", ConfigJson.Serialize(c));   // the saved file keeps its numbers
    }

    // [EDGE-copy-logs-settings-17] [AC-copy-logs-settings-2]
    [Fact]
    public void A_base_skin_path_prints_its_file_name()
    {
        var text = SettingsReport.DiagnosticsText(
            [("chara/a.tex", @"C:\Users\jane\skins\body.tex", true), ("chara/b.tex", "Some Skin Mod", false)],
            [new InertModDiagnosis.ChannelContribution("mat.mtrl", 0, 2, 1, true, true), new InertModDiagnosis.ChannelContribution("ok.mtrl", 3, 0, 0, true, true)],
            compressionRefused: true);
        Assert.DoesNotContain("jane", text);
        Assert.Contains("chara/a.tex: body.tex" + NL, text);
        Assert.Contains("chara/b.tex: Some Skin Mod (not confirmed yet)", text);
        Assert.Contains("mat.mtrl: 0, 2, 1 (FAILED)", text);
        Assert.Contains("ok.mtrl: 3, 0, 0" + NL, text);
        Assert.Contains("Compression is on but not used", text);
    }

    // [EDGE-copy-logs-settings-25]
    [Fact]
    public void No_composite_is_said_not_none()
    {
        var text = SettingsReport.DiagnosticsText([], [], false);
        Assert.Equal(2, Regex.Count(text, "no finished composite, or one is running"));
        Assert.DoesNotContain("(none)", text);
    }

    // ---- bindings ----

    private static readonly Guid DesignA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), DesignB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static OverlayColorOverride Colors(string group) => new() { Options = new() { [group] = new() { ["Red"] = [new ColorTableRowPreset()] } } };

    private static ProteusModBinding Bound(string dir, string colours, bool on = true) => new()
    {
        ModDirectory = dir, Enabled = on, Priority = 7, Options = new() { ["Style"] = ["Lace", "Bow"] }, Colors = Colors(colours),
    };

    // [AC-copy-logs-settings-3] [AC-copy-logs-settings-7] [EDGE-copy-logs-settings-15]
    [Fact]
    public void Bindings_list_their_mods_and_only_the_active_one_its_colours()
    {
        var off = new Configuration { DesignBindingEnabled = false, GearBindingEnabled = false };
        var designs = SettingsReport.DesignBindingsText(
        [
            new DesignBinding { DesignId = DesignA, DesignName = "Jane Doe's dress", Mods = [Bound("StockingsA", "ColoursA"), Bound("OffA", "x", on: false)],
                                CharacterMods = [new PenumbraModSetting { ModDirectory = "HairDir", ModName = "Hair", Enabled = true, Priority = 3 }] },
            new DesignBinding { DesignId = DesignB, DesignName = "John Roe", Mods = [Bound("StockingsB", "ColoursB"), Bound("OffB", "x", on: false)] },
        ], DesignB, off);
        Assert.Contains("Design bindings are off", designs);
        Assert.Contains($"design {DesignB} ACTIVE", designs);
        Assert.Contains($"design {DesignA}, saved", designs);
        Assert.True(designs.IndexOf(DesignB.ToString(), StringComparison.Ordinal) < designs.IndexOf(DesignA.ToString(), StringComparison.Ordinal));
        Assert.Contains("StockingsA: on, priority 7", designs);
        Assert.Contains("Style: Lace, Bow", designs);
        Assert.Contains("ColoursB", designs);
        Assert.DoesNotContain("ColoursA", designs);
        Assert.Contains("switched off: OffB", designs);
        Assert.DoesNotContain("OffA", designs);
        Assert.DoesNotContain("HairDir", designs);      // the active design's only
        Assert.DoesNotContain("Jane", designs);
        Assert.DoesNotContain("John", designs);
        Assert.Contains("their colours are left out", designs);

        var worn = new GearBinding { Slot = "Body", ItemId = 42, ItemName = "Gown", ModelSet = 6255, SwitchOffOthers = true, Mods = [Bound("WornMod", "ColoursWorn")] };
        var kept = new GearBinding { Slot = "Feet", ItemId = 43, Mods = [Bound("ShoeMod", "ColoursShoe")] };
        var gear = SettingsReport.GearBindingsText([kept, worn], k => k.ItemId == 42, off);
        Assert.Contains("Gear bindings are off", gear);
        Assert.Contains("Body item 42 (Gown, model 6255) ACTIVE", gear);
        Assert.Contains("switches every other Proteus mod off", gear);
        Assert.Contains("ShoeMod: on", gear);
        Assert.Contains("ColoursWorn", gear);
        Assert.DoesNotContain("ColoursShoe", gear);
    }

    private static readonly string[] BindingTypes = ["DesignBinding", "GearBinding", "ProteusModBinding", "PenumbraModSetting", "ModPreset"];

    // The colours and gear settings a binding carries, printed whole: option group and option names, colours, and the mod's own
    // file names. Nothing a user typed.
    private static readonly string[] ReviewedLook =
    [
        "ColorTableSubRowPreset.Diffuse", "ColorTableSubRowPreset.EmissiveColor", "ColorTableSubRowPreset.Matcap", "ColorTableSubRowPreset.Specular",
        "GearSettingsPreset.Scroll", "GearSettingsPreset.Shader", "OverlayColorOverride.Materials#key", "OverlayColorOverride.Options#key",
        "OverlayGearOverride.Materials#key", "OverlayGearOverride.Options#key",
    ];

    private static List<string> OfBindingTypes(string text) => Markers(text).Where(m => BindingTypes.Contains(m[..m.IndexOf('.')])).ToList();

    // [EDGE-copy-logs-settings-9] [EDGE-copy-logs-settings-19] [AC-copy-logs-settings-7]
    [Fact]
    public void String_fields_of_bindings_and_presets_are_reviewed()
    {
        string[] bound = ["ProteusModBinding.ModDirectory", "ProteusModBinding.Options", "ProteusModBinding.Options#key", "ProteusModBinding.StackOrder"];
        var design = Filled<DesignBinding>();
        Assert.Equal(["PenumbraModSetting.ModDirectory", "PenumbraModSetting.ModName", "PenumbraModSetting.Options", "PenumbraModSetting.Options#key", .. bound],
                     OfBindingTypes(SettingsReport.DesignBindingsText([design], design.DesignId, new Configuration())));
        Reviewed(ReviewedLook, string.Concat(Markers(SettingsReport.DesignBindingsText([design], design.DesignId, new Configuration()))
                                              .Where(m => !BindingTypes.Contains(m[..m.IndexOf('.')])).Select(m => $"<<{m}>>")));
        Assert.Equal(["GearBinding.ItemName", "GearBinding.Slot", .. bound],
                     OfBindingTypes(SettingsReport.GearBindingsText([Filled<GearBinding>()], _ => true, new Configuration())));

        var p = Filled<ModPreset>();
        PresetService.PresetInfo Info(PresetSource source) => new(p.Id, p.Name, p.Description, source, p.LastEditUtc);
        string Report(PresetSource source) => SettingsReport.ProteusModsText(
            [Mod(new ProteusMetadata { Presets = [p] }) with { Presets = [Info(source)] }], true);
        Assert.Empty(OfBindingTypes(Report(PresetSource.User)));
        Assert.Equal(["ModPreset.Name"], OfBindingTypes(Report(PresetSource.Pack)));
        Assert.Contains($"{p.Id}, made by the user", Report(PresetSource.User));
    }

    // [EDGE-copy-logs-settings-6]
    [Fact]
    public void Two_hundred_bindings_stay_small()
    {
        var heavy = Filled<OverlayColorOverride>();
        var designs = Enumerable.Range(0, 200).Select(i => new DesignBinding
        {
            DesignId = new Guid(i + 1, 0, 0, new byte[8]),
            Mods = [.. Enumerable.Range(0, 60).Select(m => new ProteusModBinding { ModDirectory = $"Mod{m}", Enabled = m < 9, Colors = heavy, Options = new() { ["Group"] = ["Option"] } })],
        }).ToList();
        var text = SettingsReport.DesignBindingsText(designs, designs[5].DesignId, new Configuration());
        Assert.InRange(text.Length, 50_000, 400_000);
        Assert.Equal(9, Regex.Count(text, "colours:"));
    }

    // [EDGE-copy-logs-settings-14]
    [Fact]
    public void Empty_lists_say_none()
    {
        Assert.Contains("(none)", SettingsReport.DesignBindingsText([], null, new Configuration()));
        Assert.Contains("(none)", SettingsReport.GearBindingsText([], _ => false, new Configuration()));
        Assert.Contains("(none)", SettingsReport.ProteusModsText([], true));
        Assert.Contains("(none)", SettingsReport.PenumbraText(DesignA, Collection(), Collection(), null, _ => default));
    }

    // ---- Penumbra ----

    // One mod with thousands of options must not bury the others, nor push them past the section's limit.
    [Fact]
    public void A_mod_with_very_many_options_lists_the_rest_after_every_other_mod()
    {
        var many = Enumerable.Range(0, SettingsReport.GroupsInPlace + 50).ToDictionary(i => $"Group {i:000}", _ => new List<string> { "On" });
        var exact = Enumerable.Range(0, SettingsReport.GroupsInPlace).ToDictionary(i => $"Exact {i:000}", _ => new List<string> { "On" });
        var mods = Collection(("Huge", S(true, 9) with { Options = many }), ("Small", S(true, 5)), ("Exact", S(true, 1) with { Options = exact }));
        var text = SettingsReport.PenumbraText(DesignA, mods, mods, null, _ => NoHold);
        int At(string s) { int i = text.IndexOf(s, StringComparison.Ordinal); Assert.True(i >= 0, s); return i; }
        Assert.True(At("Group 199: On") < At("(… 50 more option groups, at the end of this part)"));
        Assert.True(At("[Small]") < At("The other option groups of Huge [Huge]:"));
        Assert.True(At("Exact 199: On") < At("The other option groups of Huge [Huge]:"));
        Assert.True(At("The other option groups of Huge [Huge]:") < At("Group 200: On"));
        At("Group 249: On");
        Assert.DoesNotContain("The other option groups of Exact", text);

        var design = new DesignBinding { DesignId = DesignA, CharacterMods =
            [new() { ModDirectory = "Huge", Enabled = true, Options = many }, new() { ModDirectory = "Small", Enabled = true }] };
        text = SettingsReport.DesignBindingsText([design], DesignA, new Configuration());
        Assert.True(At("[Small]") < At("Group 200: On"));
    }

    private static PenumbraBridge.ModSettingsSnapshot S(bool on, int priority = 0, string[]? options = null, bool inherited = false, bool temporary = false)
        => new(on, priority, options == null ? [] : new() { ["Style"] = [.. options] }, inherited, temporary);

    private static Dictionary<string, PenumbraBridge.ModSettingsSnapshot> Collection(params (string Dir, PenumbraBridge.ModSettingsSnapshot S)[] mods)
        => mods.ToDictionary(m => m.Dir, m => m.S);

    private static readonly PenumbraBridge.TemporaryHold NoHold = new(false, false, "", false, 0);

    // [AC-copy-logs-settings-4] [EDGE-copy-logs-settings-11] [EDGE-copy-logs-settings-44]
    [Fact]
    public void Enabled_mods_are_listed_by_priority_with_options_and_inheritance()
    {
        var mods = Collection(("LowDir", S(true, 1)), ("HighDir", S(true, 9, ["Lace"], inherited: true)), ("OffDir", S(false)));
        var text = SettingsReport.PenumbraText(DesignA, mods, mods, new Dictionary<string, string> { ["HighDir"] = "High Mod" }, _ => NoHold);
        Assert.Contains($"Collection {DesignA}", text);
        Assert.Contains("- High Mod [HighDir]: priority 9, inherited" + NL + "    Style: Lace" + NL + "- LowDir [LowDir]: priority 1" + NL, text);
        Assert.DoesNotContain("OffDir", text);
        Assert.Contains("On: 2 of 3 configured", text);
        Assert.Contains("one only such a lock switches on can't be seen here", text);
        Assert.DoesNotContain("own setting:", text);
    }

    // [EDGE-copy-logs-settings-1] [EDGE-copy-logs-settings-2]
    [Fact]
    public void No_collection_and_an_unreadable_Penumbra_are_said_not_shown_as_empty()
    {
        string none = SettingsReport.PenumbraText(null, null, null, null, _ => null), unread = SettingsReport.PenumbraText(DesignA, null, null, null, _ => null),
               gone = SettingsReport.PenumbraText(null, null, null, null, _ => null, available: false);
        Assert.Contains("no player collection", none);
        Assert.Contains("did not give", unread);
        Assert.Contains("not available", gone);
        foreach (var text in new[] { none, unread, gone }) Assert.DoesNotContain("(none)", text);
    }

    // [EDGE-copy-logs-settings-10] [EDGE-copy-logs-settings-23]
    [Fact]
    public void A_temporary_setting_shows_both_and_held_off_mods_are_listed()
    {
        var inForce = Collection(("Prio", S(true, 9, ["a", "b"], temporary: true)), ("Opts", S(true, 1, ["b"], temporary: true)),
                                 ("Same", S(true, 1, ["a", "b"], temporary: true)), ("OnlyTemp", S(true, temporary: true)), ("HeldOff", S(false, temporary: true)));
        var own = Collection(("Prio", S(true, 2, ["b", "a"])), ("Opts", S(true, 1, ["a"])), ("Same", S(true, 1, ["b", "a"])), ("HeldOff", S(true, 5, ["a"])));
        PenumbraBridge.TemporaryHold? Hold(string dir) => dir == "Opts" ? null : new(true, false, dir == "Same" ? "" : "Glamourer", true, 0);

        var text = SettingsReport.PenumbraText(DesignA, inForce, own, null, Hold);
        Assert.Contains("[Prio]: priority 9, held temporarily by Glamourer" + NL + "    Style: a, b" + NL + "    the collection's own setting: on, priority 2" + NL + "- ", text);
        Assert.Contains("[Opts]: priority 1, held temporarily by unknown" + NL + "    Style: b" + NL + "    the collection's own setting: on, priority 1" + NL + "      Style: a" + NL, text);
        Assert.Contains("[Same]: priority 1, held temporarily by unknown" + NL + "    Style: a, b" + NL + "- ", text);
        Assert.Contains("the collection's own setting: none", text);
        Assert.Contains("On in the collection, held off: 1" + NL + "- HeldOff [HeldOff]: priority 5, held temporarily by Glamourer" + NL + "    Style: a", text);

        var unread = SettingsReport.PenumbraText(DesignA, inForce, null, null, Hold);
        Assert.Contains("could not be read", unread);
        Assert.Contains("[Prio]: priority 9", unread);
        Assert.DoesNotContain("own setting:", unread);
    }

    // [EDGE-copy-logs-settings-24]
    [Fact]
    public void A_locked_hold_names_its_holder_and_says_it_is_hidden()
    {
        var mods = Collection(("Held", S(true, 4)));
        var text = SettingsReport.PenumbraText(DesignA, mods, mods, null, _ => new PenumbraBridge.TemporaryHold(true, true, "Lightless", false, 0));
        Assert.Contains("[Held]: priority 4, locked by Lightless; what it sets is hidden", text);
    }

    // ---- Proteus mods ----

    private static SettingsReport.ModView Mod(ProteusMetadata metadata)
        => new("ModDir", "The Mod", 5, metadata, "the mod's own settings", null, [], null, true, false, true);

    // [AC-copy-logs-settings-5] [AC-copy-logs-settings-7]
    [Fact]
    public void A_Proteus_mod_prints_colours_switches_presets_and_driver()
    {
        Guid mine = DesignA, pack = DesignB;
        var view = Mod(new ProteusMetadata { Name = "The Mod", Author = "Jane Doe", MaskColorTableRows = [new ColorTableRowPreset()] }) with
        {
            Driver = $"preset {mine}", Live = new SettingsReport.Look(Colors("LiveGroup"), new OverlayGearOverride(), ["Style\0Lace"]), Pinned = mine,
            Presets = [new(mine, "For Jane Doe", "her look", PresetSource.User, default), new(pack, "Midnight", "author's words", PresetSource.Pack, default)],
        };
        var text = SettingsReport.ProteusModsText([view], true);
        Assert.Contains("- The Mod [ModDir]: priority 5", text);
        Assert.Contains("ambient occlusion: on; on vanilla bodies: off; on men: on", text);
        Assert.Contains($"look now from: preset {mine}", text);
        Assert.Contains("LiveGroup", text);
        Assert.Contains("stack order: Style / Lace", text);
        Assert.Contains($"{mine}, made by the user PINNED", text);
        Assert.Contains($"{pack}, the pack's \"Midnight\"" + NL, text);
        Assert.Contains(nameof(ProteusMetadata.MaskColorTableRows), text);
        Assert.Contains("presets that aren't pinned are left out", text);
        foreach (var never in new[] { "Jane", "her look", "author's words" }) Assert.DoesNotContain(never, text);
    }

    // [EDGE-copy-logs-settings-12]
    [Fact]
    public void The_driver_is_the_edit_routers_answer()
    {
        static SettingsReport.Look L(string from) => new(null, null, [from]);
        foreach (bool preset in new[] { false, true })
        foreach (bool gear in new[] { false, true })
        foreach (bool design in new[] { false, true })
        {
            var (text, look) = SettingsReport.Driver(preset, gear, design, DesignA, new GearKey("Body", 42), DesignB, () => L("preset"), () => L("gear"), () => L("design"));
            var (says, from) = OverlayEditRouter.Route(preset, gear) switch
            {
                EditTarget.Preset => ($"preset {DesignA}", "preset"),
                EditTarget.GearBinding => ("gear binding Body:42", "gear"),
                _ => design ? ($"design binding {DesignB}", "design") : ("the mod's own settings", null),
            };
            Assert.Equal(says, text);
            Assert.Equal(from, look?.Stack?.Single());
        }
    }

    // [EDGE-copy-logs-settings-13]
    [Fact]
    public void Incomplete_discovery_is_said()
    {
        Assert.Contains("some may be missing", SettingsReport.ProteusModsText([Mod(new ProteusMetadata())], false));
        Assert.DoesNotContain("some may be missing", SettingsReport.ProteusModsText([Mod(new ProteusMetadata())], true));
    }

    // ---- the sections together ----

    private static (string, Func<Task<string>>) Section(string title, string body) => (title, () => Task.FromResult(body));

    // [AC-copy-logs-settings-8] [EDGE-copy-logs-settings-26]
    [Fact]
    public async Task A_failing_section_leaves_the_others_and_prints_the_exception_type_only()
    {
        var text = await SettingsReport.BuildAsync(
        [
            Section("One", "first"),
            ("Two", () => throw new InvalidOperationException(@"C:\Users\jane\x")),
            ("Three", () => Task.FromException<string>(new UnauthorizedAccessException(@"C:\Users\jane\y"))),
            Section("Four", "last"),
        ], TimeSpan.FromSeconds(20));
        Assert.Equal($"==== One ===={NL}first{NL}{NL}==== Two ===={NL}(could not read: InvalidOperationException){NL}{NL}"
                     + $"==== Three ===={NL}(could not read: UnauthorizedAccessException){NL}{NL}==== Four ===={NL}last{NL}", text);
    }

    // [EDGE-copy-logs-settings-3]
    [Fact]
    public async Task A_silent_section_gives_up_at_the_deadline()
    {
        var silent = new TaskCompletionSource<string>();
        var text = await SettingsReport.BuildAsync([("Silent", () => silent.Task), Section("Other", "here")], TimeSpan.FromMilliseconds(300));
        Assert.Contains("==== Silent ====" + NL + "(not read: no answer in 0.3 s)", text);
        Assert.Contains("==== Other ====" + NL + "here", text);

        // Its late fault is observed: no unobserved exception is raised when it is collected.
        var unobserved = false;
        void Seen(object? _, UnobservedTaskExceptionEventArgs e) => unobserved |= e.Exception.ToString().Contains("late-settings-fault");
        TaskScheduler.UnobservedTaskException += Seen;
        try
        {
            silent.SetException(new InvalidOperationException("late-settings-fault"));
            silent = null;
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally { TaskScheduler.UnobservedTaskException -= Seen; }
        Assert.False(unobserved);
    }

    // [EDGE-copy-logs-settings-7]
    [Fact]
    public async Task A_section_over_the_cap_is_cut_at_a_line()
    {
        Assert.Equal("ab\ncd\n(… cut here: this part is too long)", SettingsReport.Cut("ab\ncd\nefgh\n", 8));
        Assert.Equal("ab\n", SettingsReport.Cut("ab\n", 3));
        var huge = string.Concat(Enumerable.Repeat("0123456789\n", SettingsReport.SectionMaxChars / 10));
        var text = await SettingsReport.BuildAsync([Section("Huge", huge), Section("Next", "intact")], TimeSpan.FromSeconds(20));
        Assert.Contains("0123456789\n(… cut here", text);
        Assert.EndsWith("==== Next ====" + NL + "intact" + NL, text);
        Assert.True(text.Length < SettingsReport.SectionMaxChars + 300);
    }

    // ---- values ----

    private static readonly string[] Awkward = ["Y'shtola Rhul", "花子 山田", "Jane \"JD\" Doe", @"Jane\Doe", "Élodie Ñu"];

    private static string Rendered(object value)
    {
        var sb = new StringBuilder();
        SettingsReport.Render(sb, "value", JsonSerializer.SerializeToElement(value), 0, _ => false);
        return sb.ToString();
    }

    // [EDGE-copy-logs-settings-4] [EDGE-copy-logs-settings-22] An escaped name would get past the scrubber.
    [Fact]
    public void Names_are_not_escaped_and_are_scrubbed()
    {
        foreach (var name in Awkward)
            foreach (var value in new object[]
                     {
                         name, new[] { name }, new Dictionary<string, string> { [name] = "x" },
                         new Dictionary<string, string> { [name] = name + new string('.', 300), ["other"] = name },
                         new[] { new string('.', 300) + name, name },
                     })
            {
                var text = Rendered(value);
                Assert.Contains(name, text);
                Assert.DoesNotContain("\\u", text);
                Assert.DoesNotContain("\\\"", text);
                Assert.DoesNotContain(@"\\", text);
                Assert.DoesNotContain(name, LogAnonymizer.Scrub(text, null, [], [name]));
            }
    }

    // [EDGE-copy-logs-settings-5]
    [Fact]
    public void Control_characters_never_start_a_line()
    {
        const string evil = "a\0b\r\n==== Proteus ====\u2028c\td";
        Assert.Equal("a / b  ==== Proteus ==== c d", SettingsReport.Clean(evil));
        foreach (var value in new object[] { evil, new Dictionary<string, string> { [evil] = evil }, new[] { evil, new string('x', 300) } })
            Assert.DoesNotContain(Rendered(value).Split('\n'), l => l.StartsWith("===="));
        var mods = Collection((evil, S(true, 1, [evil])));
        Assert.DoesNotContain(SettingsReport.PenumbraText(DesignA, mods, mods, null, _ => NoHold).Split('\n'), l => l.StartsWith("===="));
    }
}
