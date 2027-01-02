using System.Collections.Generic;
using System.Linq;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.HairPortFixtures;

namespace Proteus.Tests;

/// <summary>The Studio's "Port to all races": what it lists, and when it shows instead of the garment refit.</summary>
public class HairPortPanelTests
{
    private static readonly string Source = HairPortPlan.HairPath(801, Id);

    private static List<HairPortPanel.Row> Rows(Mod mod, HashSet<ushort>? noStyle = null, bool stale = false)
        => HairPortPanel.Rows(Source, mod.Owners, HairPortRecord.Read(mod.Root), r => noStyle?.Contains(r) != true, _ => stale);

    [Fact]
    [Trait("Plan", "AC-hair-race-port-6")]
    [Trait("Plan", "AC-cross-sex-hair-port-2")]
    public void Rows_list_every_other_same_gender_race_with_its_state()
    {
        using var mod = new Mod(defaults: new Dictionary<string, string>
        {
            [Source] = "a.mdl",
            [HairPortPlan.HairPath(1401, Id)] = "aura.mdl",                        // the author's own
            [HairPortPlan.HairPath(201, Id)] = $"Hair Ports/Default/x.mdl",         // a port of ours
        });
        mod.Put("Proteus/hairport.json", System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(
            new HairPortRecord { Ports = [new HairPortRecord.Entry { SourceGamePath = Source, TargetGamePath = HairPortPlan.HairPath(201, Id),
                                                                     File = "Hair Ports/Default/x.mdl", PortVersion = HairPortBaker.Version }] })));
        var rows = Rows(mod, noStyle: [1601]);

        Assert.Equal(HairPortPlan.SameGenderRaces(801), rows.Where(r => !r.OtherSex).Select(r => r.Race));
        Assert.Equal(HairPortPlan.OtherSexRaces(801), rows.Where(r => r.OtherSex).Select(r => r.Race));
        // The other sex listed, none of it ticked.
        Assert.Equal(HairPortPanel.State.Ported, rows.Single(r => r.Race == 201).State);
        Assert.Equal(HairPortPanel.State.Covered, rows.Single(r => r.Race == 1401).State);
        Assert.Equal(HairPortPanel.State.NoStyle, rows.Single(r => r.Race == 1601).State);
        Assert.Equal(HairPortPanel.State.Open, rows.Single(r => r.Race == 401).State);
        Assert.Equal([401, 601, 1001, 1201, 1801], HairPortPanel.DefaultTicks(rows).Keys.Select(r => (int)r).ToArray());
    }

    /// <summary>The shared read the panel and the test harness both use: the rows of the author's hairstyle, which a port
    /// of ours opened stands for.</summary>
    [Fact]
    [Trait("Plan", "AC-hair-port-qa-9")]
    public void ReadRows_matches_Rows()
    {
        using var mod = CrossSexFixtures.WomensMod();
        var game = CrossSexFixtures.Game();
        CrossSexFixtures.HandPort(mod, [101], game);
        var record = HairPortRecord.Read(mod.Root);
        var expected = HairPortPanel.Rows(CrossSexFixtures.Source, mod.Owners, record,
                                          r => game(HairPortPlan.HairPath(r, CrossSexFixtures.Id)) != null,
                                          HairPortPanel.OutOfDate(mod.Root, mod.Owners, record, game),
                                          offersEars: true, gameHasEars: _ => false);
        var (source, rows) = HairPortPanel.ReadRows(mod.Root, CrossSexFixtures.Source, null, game);
        Assert.Equal(CrossSexFixtures.Source, source);
        Assert.Equal(expected, rows);
        Assert.Equal(CrossSexFixtures.Source, HairPortPanel.ReadRows(mod.Root, CrossSexFixtures.Target, null, game).Source);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-race-port-15")]
    public void Stale_port_row_says_out_of_date_and_is_ticked()
    {
        using var mod = new Mod(defaults: new Dictionary<string, string>
        {
            [Source] = "a.mdl", [HairPortPlan.HairPath(201, Id)] = "Hair Ports/Default/x.mdl",
        });
        mod.Put("Proteus/hairport.json", System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(
            new HairPortRecord { Ports = [new HairPortRecord.Entry { SourceGamePath = Source, TargetGamePath = HairPortPlan.HairPath(201, Id),
                                                                     File = "Hair Ports/Default/x.mdl" }] })));
        var rows = Rows(mod, stale: true);
        Assert.Equal(HairPortPanel.State.Stale, rows.Single(r => r.Race == 201).State);
        Assert.Contains((ushort)201, HairPortPanel.DefaultTicks(rows).Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-race-port-20")]
    public void Race_without_the_hairstyle_is_listed_and_not_ticked()
    {
        using var mod = new Mod(defaults: new Dictionary<string, string> { [Source] = "a.mdl" });
        var rows = Rows(mod, noStyle: [1201]);
        Assert.Equal(HairPortPanel.State.NoStyle, rows.Single(r => r.Race == 1201).State);
        Assert.DoesNotContain((ushort)1201, HairPortPanel.DefaultTicks(rows).Keys);
    }

    // ── "Miqo'te with ears" ─────────────────────────────────────────────────

    /// <summary>The one line added to the list: right after each Miqo'te race, nothing else new in the panel.</summary>
    [Fact]
    [Trait("Plan", "AC-miqote-ears-1")]
    public void Each_miqote_row_is_followed_by_one_with_ears()
    {
        using var mod = EarsFixtures.HairMod();
        var rows = EarsFixtures.Rows(mod);
        var with = rows.Where(r => r.Ears).ToList();
        Assert.Equal([801, 701], with.Select(r => (int)r.Race).ToArray());
        Assert.Equal([false, true], with.Select(r => r.OtherSex).ToArray());
        foreach (var r in with)
        {
            var plain = rows[rows.IndexOf(r) - 1];
            Assert.Equal((r.Race, false), (plain.Race, plain.Ears));
            Assert.Equal($"{HairPortPanel.Label(plain)} with ears", HairPortPanel.Label(r));
        }
        Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
        Assert.Equal(17 + 2, rows.Count);
    }

    [Fact]
    [Trait("Plan", "AC-miqote-ears-4")]
    public void Ears_are_never_ticked_by_default()
    {
        using var mod = EarsFixtures.HairMod();
        Assert.Equal(HairLines.Plain, HairPortPanel.DefaultTicks(EarsFixtures.Rows(mod))[801]);
        EarsFixtures.Port(mod, ears: true);
        Assert.DoesNotContain((ushort)801, HairPortPanel.DefaultTicks(EarsFixtures.Rows(mod)).Keys);
        // Out of date: the eared line, and only it.
        mod.Put("long.mdl", HairModelOf(201, Id, 0.103f));
        Assert.Equal(HairLines.Ears, HairPortPanel.DefaultTicks(EarsFixtures.Rows(mod))[801]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-16")]
    public void An_out_of_date_switched_race_ticks_both()
    {
        using var mod = EarsFixtures.HairMod();
        EarsFixtures.Press(mod, HairLines.Both);
        mod.Put("long.mdl", HairModelOf(201, Id, 0.103f));
        var rows = EarsFixtures.Rows(mod);
        Assert.All(rows.Where(r => r.Race == 801), r => Assert.Equal(HairPortPanel.State.Stale, r.State));
        Assert.Equal(HairLines.Both, HairPortPanel.DefaultTicks(rows)[801]);
        EarsFixtures.Press(mod, HairLines.Both);
        Assert.All(EarsFixtures.Rows(mod).Where(r => r.Race == 801), r => Assert.Equal(HairPortPanel.State.Ported, r.State));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-12")]
    public void A_default_tick_of_a_mixed_race_adds_no_switch()
    {
        using var mod = EarsFixtures.HairMod(["Long", "Short"]);
        EarsFixtures.Port(mod, ears: false);
        Assert.True(HairPortWriter.Save(mod.Root, [.. EarsFixtures.Plan(mod, ears: true).Writes.Where(w => w.Into.Option == "Long")], auto: false).Ok);
        mod.Put("short.mdl", HairModelOf(201, Id, 0.105f));
        var saved = EarsFixtures.Press(mod, HairPortPanel.DefaultTicks(EarsFixtures.Rows(mod))[801]);
        Assert.Null(saved.Switch);
        Assert.Null(HairEarsSwitch.GroupOf(mod.Owners));
        Assert.All(new[] { "Long", "Short" }, o => Assert.Equal(HairEars.Version, EarsFixtures.Entry(mod, o).Ears));
    }

    /// <summary>What the panel says once the switch is there, and when it could not be written.</summary>
    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-8")]
    [Trait("Plan", "EDGE-hair-ears-toggle-17")]
    public void The_result_names_the_switch()
    {
        var s = Strings.HairPort;
        var plan = new HairPortBuilder.Plan([], new Dictionary<ushort, string>(), new HashSet<ushort>());
        HairPortWriter.Outcome Of(HairEarsSwitch.Result? r) => new(true, "", 0, [], Switch: r);
        string where = string.Format(s.EarsSwitchFmt, "Miqo'te ears");
        Assert.Contains("\"Miqo'te ears\"", where);
        Assert.Equal((where, false, false), HairPortPanel.ResultOf(plan, Of(new("Miqo'te ears", [801], true, null)), false));
        Assert.Equal(($"{where} {s.EarsSwitchOff}", false, false), HairPortPanel.ResultOf(plan, Of(new("Miqo'te ears", [801], true, null, true)), false));
        Assert.Equal((HairEarsSwitch.Failed("no"), false, true), HairPortPanel.ResultOf(plan, Of(new("Miqo'te ears", [], false, "no")), false));
        Assert.Equal((s.NothingToDo, false, false), HairPortPanel.ResultOf(plan, Of(null), false));

        using var mod = EarsFixtures.HairMod();
        var ask = EarsFixtures.Ask(mod, HairLines.Both);
        var saved = HairPortPanel.SaveByHand(mod.Root, ask, null);
        Assert.Equal((string.Format(s.DoneFmt, 1) + "\n" + where, false, false), HairPortPanel.ResultOf(ask, saved, false));
    }

    [Theory]
    [Trait("Plan", "AC-miqote-ears-5")]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Plan", "AC-hair-ears-toggle-8")]
    public void The_other_line_says_it_can_be_added(bool eared)
    {
        using var mod = EarsFixtures.HairMod();
        EarsFixtures.Port(mod, eared);
        var rows = EarsFixtures.Rows(mod).Where(r => r.Race == 801).ToList();
        var has = rows.Single(r => r.Ears == eared);
        var other = rows.Single(r => r.Ears != eared);
        Assert.Equal((HairPortPanel.State.Ported, false), (has.State, HairPortPanel.CanTick(has)));
        Assert.Equal((HairPortPanel.State.PortedOtherEars, true), (other.State, HairPortPanel.CanTick(other)));
        Assert.Equal(eared ? Strings.HairPort.RacePortedWithEars : Strings.HairPort.RacePortedWithoutEars, HairPortPanel.StateText(other));
        Assert.EndsWith("port this one too to get a switch", HairPortPanel.StateText(other));
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-1")]
    [Trait("Plan", "EDGE-miqote-ears-2")]
    [Trait("Plan", "EDGE-miqote-ears-3")]
    [InlineData("no ears", nameof(HairPortPanel.State.Open), nameof(HairPortPanel.State.NoEars))]
    [InlineData("no style", nameof(HairPortPanel.State.NoStyle), nameof(HairPortPanel.State.NoStyle))]
    [InlineData("authored", nameof(HairPortPanel.State.Covered), nameof(HairPortPanel.State.Covered))]
    [InlineData("plain port, no ears", nameof(HairPortPanel.State.Ported), nameof(HairPortPanel.State.NoEars))]
    public void Eared_row_states_and_tickability(string what, string plain, string eared)
    {
        using var mod = EarsFixtures.HairMod();
        var files = EarsFixtures.GameFiles();
        if (what.Contains("no ears")) files[EarsFixtures.Target] = HairModel(801);
        if (what == "no style") files.Remove(EarsFixtures.Target);
        if (what == "authored") CrossSexFixtures.AddFile(mod, "Long", EarsFixtures.Target, "miqo.mdl", HairModel(801));
        if (what.StartsWith("plain")) EarsFixtures.Port(mod, ears: false, EarsFixtures.Game(files));
        var rows = EarsFixtures.Rows(mod, EarsFixtures.Game(files)).Where(r => r.Race == 801).ToList();
        Assert.Equal([plain, eared], rows.Select(r => r.State.ToString()).ToArray());
        Assert.False(HairPortPanel.CanTick(rows[1]));
    }

    /// <summary>The author covers the other sex after an eared port was made there: left as it is, whichever line.</summary>
    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-20")]
    [Trait("Plan", "EDGE-hair-ears-toggle-19")]
    public void An_eared_port_of_an_authored_sex_is_not_tickable()
    {
        string man = HairPortPlan.HairPath(101, Id);
        using var mod = EarsFixtures.HairMod(source: man);
        EarsFixtures.Press(mod, HairLines.Both, source: man);
        CrossSexFixtures.AddFile(mod, "Long", HairPortPlan.HairPath(401, Id), "woman.mdl", HairModel(401));
        var rows = EarsFixtures.Rows(mod, source: man).Where(r => r.Race == 801).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => { Assert.True(r.OwnVersion); Assert.False(HairPortPanel.CanTick(r)); });
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-24")]
    [Trait("Plan", "EDGE-hair-ears-toggle-14")]
    [InlineData(HairLines.Plain)]
    [InlineData(HairLines.Ears)]
    [InlineData(HairLines.Both)]
    public void A_refusal_marks_the_lines_asked_for(object lines)
    {
        var asked = (HairLines)lines;
        var refused = new Dictionary<ushort, string> { [801] = "why" };
        var asks = new Dictionary<ushort, HairLines> { [801] = asked };
        var plain = new HairPortPanel.Row(801, HairPortPanel.State.Open);
        Assert.Equal(asked.HasFlag(HairLines.Plain) ? "why" : null, HairPortPanel.RefusalFor(plain, refused, asks));
        Assert.Equal(asked.HasFlag(HairLines.Ears) ? "why" : null, HairPortPanel.RefusalFor(plain with { Ears = true }, refused, asks));
        Assert.Null(HairPortPanel.RefusalFor(new HairPortPanel.Row(401, HairPortPanel.State.Open), refused, asks));
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-26")]
    [InlineData(true, nameof(HairPortPanel.State.Stale))]
    [InlineData(false, nameof(HairPortPanel.State.Ported))]
    public void A_stale_plain_sibling_ticks_the_eared_line(bool stale, string state)
    {
        using var mod = EarsFixtures.HairMod(["Long", "Short"]);
        EarsFixtures.Port(mod, ears: false);
        Assert.True(HairPortWriter.Save(mod.Root, [.. EarsFixtures.Plan(mod, ears: true).Writes.Where(w => w.Into.Option == "Long")], auto: false).Ok);
        if (stale) mod.Put("short.mdl", HairModelOf(201, Id, 0.105f));
        var rows = EarsFixtures.Rows(mod);
        Assert.Equal([nameof(HairPortPanel.State.PortedOtherEars), state], rows.Where(r => r.Race == 801).Select(r => r.State.ToString()).ToArray());
        Assert.Equal(stale ? HairLines.Ears : HairLines.None, HairPortPanel.DefaultTicks(rows).GetValueOrDefault((ushort)801));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-27")]
    public void When_every_source_draws_ears_the_plain_line_owns_the_ports()
    {
        using var mod = EarsFixtures.HairMod();
        EarsFixtures.Port(mod, ears: true);
        mod.Put("long.mdl", EarsFixtures.EaredSource(201));
        var rows = EarsFixtures.Rows(mod);
        Assert.DoesNotContain(rows, r => r.Ears);
        Assert.Equal(HairPortPanel.State.Stale, rows.Single(r => r.Race == 801).State);
        Assert.Equal(HairLines.Plain, HairPortPanel.DefaultTicks(rows)[801]);
    }

    [Theory]
    [Trait("Plan", "AC-hair-race-port-6")]
    [InlineData("chara/human/c0801/obj/hair/h0130/model/c0801h0130_hir.mdl", true)]
    [InlineData("chara/human/c0801/obj/face/f0001/model/c0801f0001_fac.mdl", false)]
    [InlineData("chara/equipment/e0100/model/c0201e0100_top.mdl", false)]
    [InlineData(null, false)]
    public void Panel_replaces_body_size_for_hair_models_only(string? gamePath, bool shows)
        => Assert.Equal(shows, HairPortPanel.Shows(gamePath));
}
