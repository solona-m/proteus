using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The size set's bodies without a table of their own (<see cref="DerivedBodies"/>): which installed body mods they are,
/// the bounded sizes each gets off its own options, and how the run, the panel's list and the headless keys find them.
/// Synthetic body mods: a hand-written manifest in a temp folder, models only where a rig is read.
/// </summary>
[Collection(DerivedBodiesTests.Counter)]
public sealed class DerivedBodiesTests : IDisposable
{
    private const string Top = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string Dwn = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string MenTop = "chara/equipment/e0000/model/c0101e0000_top.mdl";
    private const string MenDwn = "chara/equipment/e0000/model/c0101e0000_dwn.mdl";
    private const string RueChestS = "files/chest - smallclothes/small/chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string RueChestM = "files/chest - smallclothes/medium/chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string RueLegs = "files/legs - smallclothes/watermelon crushers - a/chara/equipment/e0000/model/c0201e0000_dwn.mdl";

    /// <summary>The tests that read <see cref="DerivedBodies.Derivations"/>, one process-wide counter, run one at a time.</summary>
    internal const string Counter = "DerivedBodies.Derivations";

    private readonly string modsRoot = Path.Combine(Path.GetTempPath(), "proteus-derived-" + Guid.NewGuid().ToString("N"));

    public DerivedBodiesTests() => Directory.CreateDirectory(modsRoot);

    public void Dispose()
    {
        try { Directory.Delete(modsRoot, recursive: true); } catch (IOException) { }
    }

    // ── synthetic body mods ──

    private sealed record Opt(string Name, params (string Path, string File)[] Files);

    private static string Group(string name, int dflt, params Opt[] options) => Group(name, dflt, "Single", options);

    private static string Group(string name, int dflt, string type, params Opt[] options)
    {
        string Files(Opt o) => string.Join(", ", o.Files.Select(f => $"\"{f.Path}\": \"{f.File.Replace("\\", "\\\\")}\""));
        string opts = string.Join(", ", options.Select(o => $"{{ \"Name\": \"{o.Name}\", \"Files\": {{ {Files(o)} }} }}"));
        return $"{{ \"Version\": 0, \"Name\": \"{name}\", \"Type\": \"{type}\", \"Priority\": 0, \"DefaultSettings\": {dflt}, \"Options\": [ {opts} ] }}";
    }

    /// <summary>A body mod in <see cref="modsRoot"/>, as the index would list it.</summary>
    private BodyModIndex.Entry Mod(string dir, string? name, params string[] groups)
    {
        string root = Path.Combine(modsRoot, dir);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            $"{{ \"FileVersion\": 4, \"Name\": \"{name ?? dir}\", \"DefaultData\": {{ \"Files\": {{}}, \"FileSwaps\": {{}}, \"Manipulations\": [] }}, "
          + $"\"Groups\": [ {string.Join(", ", groups)} ] }}");
        return new BodyModIndex.Entry(dir, name ?? dir, BodySizeCatalog.Read(root));
    }

    /// <summary>A model at a body mod's file, rigged plain or for YAS on its chest.</summary>
    private void Model(string dir, string file, bool yas)
    {
        string path = Path.Combine(modsRoot, dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, SyntheticModel.Build([], new SyntheticModel.Mesh("/mt_c0201b0001_bibo.mtrl",
            new SyntheticModel.Sub(0, TrianglesPerIsland: 3, Weights: [(yas ? "iv_c_mune_l" : "j_mune_l", 1f)]))));
    }

    /// <summary>A body named in sizes XS–L, with two families, its legs one size.</summary>
    private BodyModIndex.Entry Sized(string dir = "LavaBod+", string? name = null)
        => Mod(dir, name,
               Group("Smallclothes Body", 0,
                     new Opt("XS - Erect", (Top, "c/xs_e.mdl")), new Opt("XS - Soft", (Top, "c/xs_s.mdl")),
                     new Opt("S - Erect", (Top, "c/s_e.mdl")), new Opt("S - Soft", (Top, "c/s_s.mdl")),
                     new Opt("M - Erect", (Top, "c/m_e.mdl")), new Opt("M - Soft", (Top, "c/m_s.mdl")),
                     new Opt("L - Erect", (Top, "c/l_e.mdl"))),
               Group("Legs", 0, new Opt("Outie", (Dwn, "l/outie.mdl"))));

    /// <summary>Rue+, holding Rue's table files and named so.</summary>
    private BodyModIndex.Entry Rue(string dir = "hs-Rue+-2.2.7")
        => Mod(dir, null, Group("Chest", 0, new Opt("Small", (Top, RueChestS)), new Opt("Medium", (Top, RueChestM))),
               Group("Legs", 0, new Opt("Watermelon Crushers A", (Dwn, RueLegs))));

    private const string BiboChestM = "breasts - small clothes/nude - medium/chara/equipment/e0000/model/c0201e0000_top.mdl";

    /// <summary>Bibo+, holding one of Bibo's table files and named so. (Rue's files are shared by YAB: HS lays both out alike.)</summary>
    private BodyModIndex.Entry Bibo(string dir = "Bibo+ 2.0") => Mod(dir, null, Group("Chest", 0, new Opt("Medium", (Top, BiboChestM))));

    private static SizeSetRefit.OfferBasis Basis(params (string Race, string Slot)[] needs)
        => new(needs.Select(n => n.Race).ToHashSet(), needs.ToHashSet(), false);

    // ── the list ──

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-1")]
    public void InstalledList_is_installed_known_then_derived_women_before_men()
    {
        // [AC-size-set-installed-bodies-1] Bibo+ installed, Rue not: Bibo listed, no Rue row; then the other bodies by
        // folder as spelled on disk, women's before men's.
        var men = Mod("Gentleman Body", null, Group("Torso", 0, new Opt("A", (MenTop, "t/a.mdl"))));
        var installed = new List<BodyModIndex.Entry> { Bibo(), Sized("zeta Body"), Sized("Alpha Body"), men };
        var listed = SupportedBodies.InstalledList(installed);
        Assert.Equal(["bibo", "mod:women:alpha body", "mod:women:zeta body", "mod:men:gentleman body"], listed.Select(l => l.Key));
        Assert.Equal(["Bibo", "Alpha Body", "zeta Body", "Gentleman Body"], listed.Select(l => l.Label));
        Assert.DoesNotContain(listed, l => l.Key == "rue");
        Assert.Null(listed[0].From);
        Assert.NotNull(listed[1].From);
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-1")]
    [Trait("Plan", "AC-size-set-installed-bodies-9")]
    public void Offered_filters_known_by_race_and_derived_by_race_and_slot()
    {
        // [AC-size-set-installed-bodies-1] [AC-size-set-installed-bodies-9] Women's chest pieces: the women's bodies, no
        // men's; men's pieces: the men's body without a table, never a "(for men)" of it.
        var men = Mod("Gentleman Body", null, Group("Torso", 0, new Opt("A", (MenTop, "t/a.mdl"))));
        var installed = new List<BodyModIndex.Entry> { Bibo(), Sized(), men };
        var listed = SupportedBodies.InstalledList(installed);
        var women = SizeSetRefit.Offered(Basis(("0201", "_top")) with { Across = true }, listed, installed: installed);
        Assert.Equal(["bibo", "mod:women:lavabod+"], women.Where(c => !c.ForMen).Select(c => c.Key));
        Assert.DoesNotContain(women, c => c.Key.StartsWith("mod:men:", StringComparison.Ordinal));
        var mens = SizeSetRefit.Offered(Basis(("0101", "_top")), listed, installed: installed);
        Assert.Equal(["mod:men:gentleman body"], mens.Select(c => c.Key));
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-9")]
    public void Mens_derived_bodies_are_offered_for_mens_pieces_only()
    {
        // [AC-size-set-installed-bodies-9] "(for men)" only for known men's bodies listed — none here, none offered.
        var men = Mod("Gentleman Body", null, Group("Torso", 0, new Opt("A", (MenTop, "t/a.mdl"))));
        var installed = new List<BodyModIndex.Entry> { Sized(), men };
        var listed = SupportedBodies.InstalledList(installed);
        var offered = SizeSetRefit.Offered(Basis(("0201", "_top")) with { Across = true }, listed, installed: installed);
        Assert.DoesNotContain(offered, c => c.ForMen);
        Assert.DoesNotContain(offered, c => c.Key.EndsWith(SizeSetRefit.AcrossSuffix, StringComparison.Ordinal));
        var withTbse = SizeSetRefit.Offered(Basis(("0201", "_top")) with { Across = true },
                                            [.. listed, new SupportedBodies.Listed("tbse", "TBSE", true)], installed: installed);
        Assert.Equal(["tbse" + SizeSetRefit.AcrossSuffix], withTbse.Where(c => c.ForMen).Select(c => c.Key));
    }

    // ── known keys untouched ──

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-2")]
    public void Known_keys_resolve_to_the_same_tables()
    {
        // [AC-size-set-installed-bodies-2] The installed-aware lookups answer a known key with the very table, and never
        // build a derived one.
        var installed = new List<BodyModIndex.Entry> { Rue(), Sized() };
        int before = DerivedBodies.Derivations;
        foreach (var (key, _, _) in SupportedBodies.Choices)
            foreach (string slot in new[] { "_top", "_dwn" })
                foreach (bool yas in new[] { false, true })
                    Assert.Same(SupportedBodies.Of(key, slot, yas), SupportedBodies.Of(key, slot, yas, installed));
        Assert.True(SupportedBodies.Installed("rue", installed));
        Assert.False(SupportedBodies.Installed("bibo", installed));
        Assert.Equal(before, DerivedBodies.Derivations);
    }

    // ── the sizes ──

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-3")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-8")]
    public void Size_named_options_give_one_family_per_size()
    {
        // [AC-size-set-installed-bodies-3] [EDGE-size-set-installed-bodies-8] XS–L from one family ("Erect": the most
        // sizes, and the default's), saved under the folder in its own case.
        var body = Sized();
        var top = SupportedBodies.Of("mod:women:lavabod+", "_top", false, [body])!;
        Assert.Equal(["XS", "S", "M", "L"], top.Sizes.Select(s => s.Name));
        Assert.Equal(["c/xs_e.mdl", "c/s_e.mdl", "c/m_e.mdl", "c/l_e.mdl"], top.Sizes.Select(s => s.Rel));
        Assert.Equal(["LavaBod+ XS", "LavaBod+ S", "LavaBod+ M", "LavaBod+ L"], top.Sizes.Select(s => SupportedBodies.OptionName(top, s)));
        Assert.True(top.Sizes.Count <= 5);
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-4")]
    public void Unnamed_options_give_the_default_option()
    {
        // [AC-size-set-installed-bodies-4] No size words: one size, the option the group starts on — counted with the
        // file-less heading, as Penumbra counts — saved under the folder alone.
        var body = Mod("LavaBod+", null, Group("Chest", 2,
            new Opt("--- Shapes ---"), new Opt("Sugar", (Top, "c/sugar.mdl")), new Opt("Cupcake", (Top, "c/cupcake.mdl")),
            new Opt("Melon", (Top, "c/melon.mdl"))));
        var top = SupportedBodies.Of("mod:women:lavabod+", "_top", false, [body])!;
        var size = Assert.Single(top.Sizes);
        Assert.Equal("", size.Name);
        Assert.Equal("c/cupcake.mdl", size.Rel);
        Assert.Equal("LavaBod+", SupportedBodies.OptionName(top, size));
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-5")]
    public void From_names_each_size_s_option()
    {
        // [AC-size-set-installed-bodies-5] The row's tooltip lines: chest first, each size and the option it is from.
        var d = DerivedBodies.Resolve("mod:women:lavabod+", [Sized()])!;
        Assert.Equal("Chest: LavaBod+ XS ← Smallclothes Body / XS - Erect", d.From[0]);
        Assert.Contains("Legs: LavaBod+ ← Legs / Outie", d.From);
        Assert.Equal(5, d.From.Count);
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-6")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-21")]
    public void Ticks_for_unlisted_bodies_are_kept_and_not_run()
    {
        // [AC-size-set-installed-bodies-6] [EDGE-size-set-installed-bodies-21] Ticks for a known and a derived body not
        // installed: neither offered, neither run, and the settings untouched.
        var ticks = new List<string> { "bibo", "mod:women:gone", "rue" };
        var installed = new List<BodyModIndex.Entry> { Rue() };
        var offered = SizeSetRefit.Offered(Basis(("0201", "_top")), SupportedBodies.InstalledList(installed), installed: installed);
        Assert.Equal(["rue"], Proteus.Gui.SizeSetPanel.KeysToRun(offered, ticks));
        Assert.Equal(["bibo", "mod:women:gone", "rue"], ticks);
    }

    // ── which mods are known bodies ──

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-1")]
    public void Named_known_body_mod_is_not_also_derived()
    {
        // [EDGE-size-set-installed-bodies-1]
        var rue = Rue();
        var listed = SupportedBodies.InstalledList([rue]);
        Assert.Contains(listed, l => l.Key == "rue");
        Assert.DoesNotContain(listed, l => DerivedBodies.IsKey(l.Key));
        Assert.Null(DerivedBodies.Resolve("mod:women:hs-rue+-2.2.7", [rue]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-2")]
    public void Named_old_copy_and_renamed_full_copy_are_not_derived()
    {
        // [EDGE-size-set-installed-bodies-2] An old copy keeping the name, and a renamed copy holding every file of the
        // table that Find picks: neither listed as a body of its own.
        var renamed = Mod("Body Pack", null,
            Group("Chest", 0, new Opt("Small", (Top, RueChestS)), new Opt("Medium", (Top, RueChestM)),
                  new Opt("Large", (Top, "files/chest - smallclothes/large/chara/equipment/e0000/model/c0201e0000_top.mdl"))),
            Group("Legs", 0, new Opt("WC", (Dwn, RueLegs))));
        Assert.Empty(SupportedBodies.InstalledList([renamed]).Where(l => DerivedBodies.IsKey(l.Key)));
        var old = Rue("hs-Rue+-2.0");
        var installed = new List<BodyModIndex.Entry> { Rue(), old };
        Assert.Equal(SupportedBodies.InstalledList([Rue()]).Select(l => l.Key), SupportedBodies.InstalledList(installed).Select(l => l.Key));
        Assert.DoesNotContain(SupportedBodies.InstalledList(installed), l => DerivedBodies.IsKey(l.Key));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-3")]
    public void Body_holding_Rosaline_numbered_paths_is_still_listed()
    {
        // [EDGE-size-set-installed-bodies-3] Numbered paths alone are no known body: a different body holding Rosaline's
        // files/common/N, beside the real Rosaline, is a body of its own.
        var rosaline = Mod("Rosaline", null, Group("Chest", 0, new Opt("Medium", (Top, "files/common/5/c0201e0000_top.mdl"))),
                           Group("Legs", 0, new Opt("Hip Dips", (Dwn, "files/common/13/c0201e0000_dwn.mdl"))));
        var other = Mod("Uranus Redux", null,
            Group("Chest", 0, new Opt("Medium", (Top, "files/common/5/c0201e0000_top.mdl")),
                  new Opt("Large", (Top, "files/common/6/c0201e0000_top.mdl"))));
        var listed = SupportedBodies.InstalledList([rosaline, other]);
        Assert.Contains(listed, l => l.Key == "mod:women:uranus redux");
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-4")]
    public void Folder_named_like_a_known_body_is_not_derived()
    {
        // [EDGE-size-set-installed-bodies-4]
        var rue = Mod("rue", null, Group("Chest", 0, new Opt("A", (Top, "x/a.mdl"))));
        Assert.Equal(("rue", "Rue"), DerivedBodies.Excluded(rue, [rue]));
        Assert.Null(DerivedBodies.Resolve("mod:women:rue", [rue]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-5")]
    public void Many_unnamed_options_give_one_size()
    {
        // [EDGE-size-set-installed-bodies-5] 114 chests with no size words: one size, never every option.
        var options = Enumerable.Range(0, 114).Select(i => new Opt($"Shape {(char)('A' + i % 26)}{i}", (Top, $"c/{i}.mdl"))).ToArray();
        var body = Mod("Neo Like", null, Group("Chest", 0, options));
        var top = SupportedBodies.Of("mod:women:neo like", "_top", false, [body])!;
        Assert.Equal("c/0.mdl", Assert.Single(top.Sizes).Rel);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-6")]
    public void Repeated_names_under_headings_take_the_richest_heading()
    {
        // [EDGE-size-set-installed-bodies-6] "SFW M" under two headings; the heading naming three sizes wins.
        var body = Mod("Neo Like", null, Group("Chest", 1,
            new Opt("--- Almond ---"), new Opt("SFW M", (Top, "a/m.mdl")),
            new Opt("--- Round ---"), new Opt("SFW S", (Top, "r/s.mdl")), new Opt("SFW M", (Top, "r/m.mdl")),
            new Opt("SFW L", (Top, "r/l.mdl"))));
        var top = SupportedBodies.Of("mod:women:neo like", "_top", false, [body])!;
        Assert.Equal(["r/s.mdl", "r/m.mdl", "r/l.mdl"], top.Sizes.Select(s => s.Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-7")]
    public void Sizes_in_two_groups_take_the_richest_then_first()
    {
        // [EDGE-size-set-installed-bodies-7] Two groups naming S–L alike: the first; one naming more: that one.
        var tie = Mod("Two Groups", null,
            Group("Body", 0, new Opt("S", (Top, "b/s.mdl")), new Opt("M", (Top, "b/m.mdl"))),
            Group("Toggle", 0, new Opt("SFW S", (Top, "t/s.mdl")), new Opt("SFW M", (Top, "t/m.mdl"))));
        Assert.Equal(["b/s.mdl", "b/m.mdl"], SupportedBodies.Of("mod:women:two groups", "_top", false, [tie])!.Sizes.Select(s => s.Rel));
        var richer = Mod("Richer", null,
            Group("Body", 0, new Opt("S", (Top, "b/s.mdl")), new Opt("M", (Top, "b/m.mdl"))),
            Group("Toggle", 0, new Opt("SFW S", (Top, "t/s.mdl")), new Opt("SFW M", (Top, "t/m.mdl")), new Opt("SFW L", (Top, "t/l.mdl"))));
        Assert.Equal(["t/s.mdl", "t/m.mdl", "t/l.mdl"], SupportedBodies.Of("mod:women:richer", "_top", false, [richer])!.Sizes.Select(s => s.Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-9")]
    public void Yiggle_beside_plain_gives_one_rig()
    {
        // [EDGE-size-set-installed-bodies-9] "Yiggle - Small" beside "Small", rigged to match: a plain default gives the
        // plain table; a Yiggle default the YAS one.
        Opt[] options = [new("Small", (Top, "c/s.mdl")), new("Medium", (Top, "c/m.mdl")),
                         new("Yiggle - Small", (Top, "c/ys.mdl")), new("Yiggle - Medium", (Top, "c/ym.mdl"))];
        foreach (var (dir, dflt, yas) in new[] { ("Plain Default", 0, false), ("Yiggle Default", 2, true) })
        {
            Mod(dir, null, Group("Chest", dflt, options));
            foreach (var (file, rig) in new[] { ("c/s.mdl", false), ("c/m.mdl", false), ("c/ys.mdl", true), ("c/ym.mdl", true) })
                Model(dir, file, rig);
            var body = new BodyModIndex.Entry(dir, dir, BodySizeCatalog.Read(Path.Combine(modsRoot, dir)));
            string key = DerivedBodies.KeyOf(dir, false);
            Assert.Null(SupportedBodies.Of(key, "_top", !yas, [body]));
            var top = SupportedBodies.Of(key, "_top", yas, [body])!;
            Assert.Equal(yas ? ["c/ys.mdl", "c/ym.mdl"] : ["c/s.mdl", "c/m.mdl"], top.Sizes.Select(s => s.Rel));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-10")]
    public void Mixed_rig_takes_plain_twin_or_drops_the_size()
    {
        // [EDGE-size-set-installed-bodies-10] One family whose M is YAS-rigged: the table is plain, M swapped for its plain
        // twin "M Plain"... none here, so M is left out; with fewer than two left, the default rule applies.
        var body = Mod("Mixed", null, Group("Chest", 0,
            new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl")), new Opt("L", (Top, "c/l.mdl"))));
        Model("Mixed", "c/s.mdl", false);
        Model("Mixed", "c/m.mdl", true);
        Model("Mixed", "c/l.mdl", false);
        body = new BodyModIndex.Entry("Mixed", "Mixed", BodySizeCatalog.Read(Path.Combine(modsRoot, "Mixed")));
        var top = SupportedBodies.Of("mod:women:mixed", "_top", false, [body])!;
        Assert.Equal(["S", "L"], top.Sizes.Select(s => s.Name));
        Assert.False(top.Yas);

        var lone = Mod("Lone", null, Group("Chest", 1, new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl"))));
        Model("Lone", "c/s.mdl", false);
        Model("Lone", "c/m.mdl", true);
        lone = new BodyModIndex.Entry("Lone", "Lone", BodySizeCatalog.Read(Path.Combine(modsRoot, "Lone")));
        var one = SupportedBodies.Of("mod:women:lone", "_top", true, [lone])!;
        Assert.Equal("c/m.mdl", Assert.Single(one.Sizes).Rel);   // the default option, rigged for YAS

        // With a plain twin: "Yiggle M" is YAS beside a plain "M" in the same group at the same game path, so the plain
        // table takes "M" for that size.
        Mod("Twin", null, Group("Chest", 0, new Opt("Yiggle S", (Top, "c/ys.mdl")), new Opt("Yiggle M", (Top, "c/ym.mdl")),
                                new Opt("Yiggle L", (Top, "c/yl.mdl")), new Opt("M", (Top, "c/m.mdl")), new Opt("S", (Top, "c/s.mdl"))));
        foreach (var (file, rig) in new[] { ("c/ys.mdl", false), ("c/ym.mdl", true), ("c/yl.mdl", false), ("c/m.mdl", false), ("c/s.mdl", false) })
            Model("Twin", file, rig);
        var twin = new BodyModIndex.Entry("Twin", "Twin", BodySizeCatalog.Read(Path.Combine(modsRoot, "Twin")));
        var swapped = SupportedBodies.Of("mod:women:twin", "_top", false, [twin])!;
        Assert.False(swapped.Yas);
        Assert.Equal(["S", "M", "L"], swapped.Sizes.Select(s => s.Name));
        Assert.Equal(["c/ys.mdl", "c/m.mdl", "c/yl.mdl"], swapped.Sizes.Select(s => s.Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-11")]
    public void Both_sexes_give_two_keys()
    {
        // [EDGE-size-set-installed-bodies-11]
        var both = Mod("Unisex Body", null, Group("Chest", 0,
            new Opt("S", (Top, "w/s.mdl")), new Opt("M", (Top, "w/m.mdl")), new Opt("Men", (MenTop, "m/a.mdl"))));
        var tables = DerivedBodies.TablesOf(both);
        Assert.Equal(["mod:women:unisex body", "mod:men:unisex body"], tables.Select(t => t.Key));
        Assert.Equal(["w/s.mdl", "w/m.mdl"], tables[0].Top!.Sizes.Select(s => s.Rel));
        Assert.Equal("m/a.mdl", Assert.Single(tables[1].Top!.Sizes).Rel);
        Assert.Equal("0101", tables[1].Top!.Race);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-12")]
    public void Other_races_only_is_not_listed()
    {
        // [EDGE-size-set-installed-bodies-12]
        var hroth = Mod("Hroth Body", null, Group("Chest", 0, new Opt("A", ("chara/equipment/e0000/model/c1501e0000_top.mdl", "h/a.mdl"))));
        Assert.Empty(DerivedBodies.TablesOf(hroth));
        Assert.Empty(SupportedBodies.InstalledList([hroth]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-13")]
    public void Unresolvable_default_takes_the_first_option()
    {
        // [EDGE-size-set-installed-bodies-13] A multi-choice group, an unreadable default, a default with no model.
        var multi = Mod("Multi", null, Group("Chest", 1, "Multi", new Opt("Sugar", (Top, "c/a.mdl")), new Opt("Melon", (Top, "c/b.mdl"))));
        var bad = Mod("Bad", null, Group("Chest", -1, new Opt("Sugar", (Top, "c/a.mdl")), new Opt("Melon", (Top, "c/b.mdl"))));
        var bare = Mod("Bare", null, Group("Chest", 0, new Opt("None"), new Opt("Sugar", (Top, "c/a.mdl")), new Opt("Melon", (Top, "c/b.mdl"))));
        foreach (var body in new[] { multi, bad, bare })
            Assert.Equal("c/a.mdl", Assert.Single(SupportedBodies.Of(DerivedBodies.KeyOf(body.Dir, false), "_top", false, [body])!.Sizes).Rel);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-14")]
    public void Legs_pairing_order()
    {
        // [EDGE-size-set-installed-bodies-14] The chest option's own legs; else the same-named legs size; else the only
        // legs size; else none — and legs following an unpaired chest size have nowhere to go.
        var own = Mod("Own", null, Group("Body", 0,
            new Opt("S", (Top, "c/s.mdl"), (Dwn, "l/s.mdl")), new Opt("M", (Top, "c/m.mdl"), (Dwn, "l/m.mdl"))));
        Assert.Equal(["l/s.mdl", "l/m.mdl"], SupportedBodies.Of("mod:women:own", "_top", false, [own])!.Sizes.Select(s => s.LegsRel));

        var named = Mod("Named", null, Group("Chest", 0, new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl"))),
                        Group("Hips", 0, new Opt("Small", (Dwn, "l/s.mdl")), new Opt("Medium", (Dwn, "l/m.mdl"))));
        Assert.Equal(["l/s.mdl", "l/m.mdl"], SupportedBodies.Of("mod:women:named", "_top", false, [named])!.Sizes.Select(s => s.LegsRel));

        var one = Sized("One Legs");
        Assert.All(SupportedBodies.Of("mod:women:one legs", "_top", false, [one])!.Sizes, s => Assert.Equal("l/outie.mdl", s.LegsRel));

        var none = Mod("No Legs", null, Group("Chest", 0, new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl"))));
        var unpaired = SupportedBodies.Of("mod:women:no legs", "_top", false, [none])!.Sizes[0];
        Assert.Null(unpaired.LegsRel);
        Assert.Null(SizeSetRefit.TargetRel(followsChest: true, across: true, unpaired, "x.mdl"));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-15")]
    public void Unreadable_model_counts_as_plain()
    {
        // [EDGE-size-set-installed-bodies-15] A garbage model and a missing one: plain, nothing thrown.
        var body = Mod("Garbage", null, Group("Chest", 0, new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl"))));
        Directory.CreateDirectory(Path.Combine(modsRoot, "Garbage", "c"));
        File.WriteAllBytes(Path.Combine(modsRoot, "Garbage", "c", "s.mdl"), [1, 2, 3, 4, 5]);
        var top = SupportedBodies.Of("mod:women:garbage", "_top", false, [body]);
        Assert.NotNull(top);
        Assert.False(top!.Yas);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-16")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-17")]
    public void Yas_only_body_is_preferred_and_gets_a_game_body()
    {
        // [EDGE-size-set-installed-bodies-16] [EDGE-size-set-installed-bodies-17] A body whose one table is YAS: found
        // for yas only, installed, in bodyMods, preferred on a tie, and its race given a game body for shoes and gloves.
        Mod("Yas Only", null, Group("Chest", 0, new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl"))));
        Model("Yas Only", "c/s.mdl", true);
        Model("Yas Only", "c/m.mdl", true);
        var body = new BodyModIndex.Entry("Yas Only", "Yas Only", BodySizeCatalog.Read(Path.Combine(modsRoot, "Yas Only")));
        const string key = "mod:women:yas only";
        Assert.Null(SupportedBodies.Of(key, "_top", false, [body]));
        Assert.True(SupportedBodies.Of(key, "_top", true, [body])!.Yas);
        Assert.True(SupportedBodies.Installed(key, [body]));
        Assert.Contains(SizeSetBatch.BodyModsOf([key], [body]), r => r.Yas && r.Folder == "Yas Only");
        var request = new SizeSetRefit.Request("x", [key], false, false, [body]);
        Assert.Equal("Yas Only", SizeSetRefit.Preferred(request, "_top", "0201", "fallback"));
        Assert.True(SizeSetRefit.GameBodies([key], _ => null, ends: true).ContainsKey("0201"));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-18")]
    public void GameBodies_takes_the_race_from_the_key()
    {
        // [EDGE-size-set-installed-bodies-18] Prepare runs with no bodies read: a men's key still gives the men's game body.
        var log = NSubstitute.Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var prepared = SizeSetLaunch.Prepare(new Dictionary<string, string>(), modsRoot, _ => null, modsRoot,
                                             ["mod:men:gentleman body"], false, false, ends: true, false, false, null, "retired",
                                             _ => null, log);
        Assert.Empty(prepared.Request.Bodies);
        Assert.NotNull(prepared.Request.GameBody!("0101"));
        Assert.Null(prepared.Request.GameBody!("0201"));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-19")]
    public void Open_mod_is_not_offered_for_itself()
    {
        // [EDGE-size-set-installed-bodies-19]
        var body = Sized();
        var listed = SupportedBodies.InstalledList([body]);
        Assert.Empty(SizeSetRefit.Offered(Basis(("0201", "_top")), listed, excludeDir: "LavaBod+", installed: [body]));
        Assert.Single(SizeSetRefit.Offered(Basis(("0201", "_top")), listed, installed: [body]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-20")]
    public void Display_name_change_keeps_key_and_label()
    {
        // [EDGE-size-set-installed-bodies-20] The same folder under another Penumbra name: same key, same label.
        var a = Sized("LavaBod+", "LavaBod+ 2.2");
        var b = a with { Name = "My favourite body" };
        Assert.Equal(DerivedBodies.Resolve("mod:women:lavabod+", [a])!.Label, DerivedBodies.Resolve("mod:women:lavabod+", [b])!.Label);
        Assert.Equal("LavaBod+", SupportedBodies.InstalledList([b]).Single().Label);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-22")]
    public void Key_matches_folder_case_insensitively()
    {
        // [EDGE-size-set-installed-bodies-22]
        var body = Sized();
        Assert.NotNull(DerivedBodies.Resolve("mod:women:LAVABOD+", [body]));
        Assert.NotNull(DerivedBodies.Resolve("MOD:Women:lavabod+", [body]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-25")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-33")]
    public void Missing_or_wrong_sex_derived_key_says_not_installed_not_no_body_for_race()
    {
        // [EDGE-size-set-installed-bodies-25] [EDGE-size-set-installed-bodies-33] A key whose folder is not installed, or
        // of the other sex: not installed — the run goes on to say so, never "none is of its race".
        var body = Sized();
        Assert.False(SupportedBodies.Installed("mod:women:gone", [body]));
        Assert.False(SupportedBodies.Installed("mod:men:lavabod+", [body]));
        Assert.True(SizeSetRefit.ForRace("mod:women:gone", "_top", "0201", [body]));
        var notes = new List<string>();
        var (table, mod, missing) = SizeSetRefit.BodyFor("mod:women:gone", "_top", false, [body], null, notes, "Top");
        Assert.Null(table);
        Assert.Null(mod);
        Assert.Contains("gone", missing);
        Assert.Single(notes);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-27")]
    public void Resolve_only_looks_up_installed_dirs()
    {
        // [EDGE-size-set-installed-bodies-27] Keys with separators, dots or nothing are not keys; a folder outside the
        // installed list — even one sitting right beside the mods folder — is never resolved.
        foreach (string bad in new[] { "mod:women:", "mod:women:.", "mod:women:..", "mod:women:a\\b", "mod:women:../x", "mod:x:y" })
            Assert.False(DerivedBodies.TryParse(bad, out _, out _), bad);
        string beside = Path.Combine(modsRoot, "outside");
        Directory.CreateDirectory(beside);
        File.Copy(Path.Combine(modsRoot, Sized().Dir, PenumbraModMeta.MetaFile), Path.Combine(beside, PenumbraModMeta.MetaFile));
        Assert.Null(DerivedBodies.Resolve("mod:women:outside", [Sized()]));     // a body mod on disk, but not installed
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-30")]
    public void Body_without_the_pieces_slot_is_not_offered()
    {
        // [EDGE-size-set-installed-bodies-30] A chest-only body offered to a legs-only mod: not offered.
        var chestOnly = Mod("Chest Only", null, Group("Chest", 0, new Opt("S", (Top, "c/s.mdl")), new Opt("M", (Top, "c/m.mdl"))));
        var listed = SupportedBodies.InstalledList([chestOnly]);
        Assert.Empty(SizeSetRefit.Offered(Basis(("0201", "_dwn")), listed, installed: [chestOnly]));
        Assert.Single(SizeSetRefit.Offered(Basis(("0201", "_top")), listed, installed: [chestOnly]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-31")]
    public void Mixed_keys_keep_the_known_preference_and_panel_and_cli_order_alike()
    {
        // [EDGE-size-set-installed-bodies-31] Rue ticked beside a derived body: the tie still goes to Rue's mod; and the
        // panel's order for these bodies is the CLI's.
        var rue = Rue();
        var zeta = Sized("Zeta");
        var alpha = Sized("alpha");
        var installed = new List<BodyModIndex.Entry> { zeta, rue, alpha };
        var request = new SizeSetRefit.Request("x", ["rue", "mod:women:zeta"], false, false, installed);
        Assert.Equal(rue.Dir, SizeSetRefit.Preferred(request, "_top", "0201", "fallback"));
        var panel = SizeSetRefit.Offered(Basis(("0201", "_top")), SupportedBodies.InstalledList(installed), installed: installed)
                                .Select(c => c.Key).ToList();
        var cli = SizeSetBatch.ParseKeys(string.Join(", ", Enumerable.Reverse(panel)), out _)!;
        Assert.Equal(["rue", "yab", "yab-buff", "mod:women:alpha", "mod:women:zeta"], panel);
        Assert.Equal(panel, cli);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-32")]
    public void New_catalog_instance_is_derived_again_and_exclusions_follow_the_list()
    {
        // [EDGE-size-set-installed-bodies-32] A body updated (a new catalog): its new sizes, not the cached ones. A list
        // with the known body named after it: excluded there, listed in the list without.
        var body = Sized("Changing");
        Assert.Equal(4, SupportedBodies.Of("mod:women:changing", "_top", false, [body])!.Sizes.Count);
        var updated = Mod("Changing", null, Group("Chest", 0, new Opt("S", (Top, "c/s2.mdl")), new Opt("M", (Top, "c/m2.mdl"))));
        Assert.Equal(["c/s2.mdl", "c/m2.mdl"], SupportedBodies.Of("mod:women:changing", "_top", false, [updated])!.Sizes.Select(s => s.Rel));

        var named = Mod("Uranus", "Rue but renamed", Group("Chest", 0, new Opt("Small", (Top, RueChestS)), new Opt("B", (Top, "c/b.mdl"))));
        Assert.Null(DerivedBodies.Resolve("mod:women:uranus", [named]));            // its name says Rue: Rue's
        var plain = named with { Name = "Uranus" };
        Assert.NotNull(DerivedBodies.Resolve("mod:women:uranus", [plain]));         // a new list: worked out again
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-34")]
    public void Derived_option_name_matching_the_authors_is_left_as_the_authors()
    {
        // [EDGE-size-set-installed-bodies-34] A derived size's option name is an ordinary option name: the run's
        // "already there" check comes before anything else for it, and an option of that name the author made is theirs.
        var top = SupportedBodies.Of("mod:women:lavabod+", "_top", false, [Sized()])!;
        Assert.Equal("LavaBod+ S", SupportedBodies.OptionName(top, top.Sizes[1]));
        string loop = SourceText.Read("Proteus/Services/SizeSet/SizeSetRefit.cs");
        int name = loop.IndexOf("string option = SupportedBodies.OptionName(body, size);", StringComparison.Ordinal);
        int there = loop.IndexOf("if (group.AlreadyThere(option, request.Remake))", name, StringComparison.Ordinal);
        int pair = loop.IndexOf("BodyRetarget.BuildPair(piece.Slot", name, StringComparison.Ordinal);
        Assert.True(name > 0 && there > name && pair > there);
        Assert.Contains("existing.Contains(option) && (!ours.Contains(option)", loop);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-36")]
    public void Atr_body_sizes_are_chest_entries()
    {
        // [EDGE-size-set-installed-bodies-36] Chest entries carry "|": a size of them is the entry, found again by file.
        var entry = new BodyModIndex.Entry("Nirae Like", "Nirae Like", new BodySizeCatalog(Path.Combine(modsRoot, "Nirae Like"),
        [
            new BodyOption("Chest Shape", "Slim", "Small Perky", "files\\top.mdl|Small Perky", Top, "_top"),
            new BodyOption("Chest Shape", "Slim", "Medium Perky", "files\\top.mdl|Medium Perky", Top, "_top", DefaultShape: true),
            new BodyOption("Chest Shape", "Slim", "Large Perky", "files\\top.mdl|Large Perky", Top, "_top"),
        ]));
        var top = SupportedBodies.Of("mod:women:nirae like", "_top", false, [entry])!;
        Assert.Equal(["S", "M", "L"], top.Sizes.Select(s => s.Name));
        Assert.All(top.Sizes, s => Assert.NotNull(SizeSetRefit.OptionByFile(entry.Catalog.For("_top"), s.Rel)));
        Assert.Contains('|', top.Sizes[0].Rel);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-37")]
    public void Labels_keep_the_folder_s_own_case()
    {
        // [EDGE-size-set-installed-bodies-37] Asked in any case, a body is called by its folder as spelled on disk; only a
        // key that resolves to nothing is called by its own (lower-cased) folder.
        var body = Sized();
        foreach (string key in SizeSetBatch.ParseKeys("MOD:Women:LAVABOD+", out _)!.Append("mod:women:lavabod+"))
        {
            var d = DerivedBodies.Resolve(key, [body])!;
            Assert.Equal("LavaBod+", d.Label);
            Assert.Equal("LavaBod+ XS", SupportedBodies.OptionName(d.Top!, d.Top!.Sizes[0]));
        }
        Assert.Equal("LavaBod+", SupportedBodies.InstalledList([body]).Single().Label);
        Assert.Equal("gone", DerivedBodies.LabelOf("mod:women:gone"));
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-5")]
    public void From_keeps_chest_first_and_each_part_in_size_order()
    {
        // [AC-size-set-installed-bodies-5] One chest size and two legs sizes: chest first, the legs still S then M (a sort
        // that is not stable would reverse them).
        var body = Mod("Hips", null, Group("Chest", 0, new Opt("Sugar", (Top, "c/sugar.mdl"))),
                       Group("Hips", 0, new Opt("Small", (Dwn, "l/s.mdl")), new Opt("Medium", (Dwn, "l/m.mdl"))));
        var d = DerivedBodies.Resolve("mod:women:hips", [body])!;
        Assert.Equal(3, d.From.Count);
        Assert.StartsWith("Chest:", d.From[0]);
        Assert.Contains("Hips S", d.From[1]);
        Assert.Contains("Hips M", d.From[2]);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-4")]
    public void Folder_named_like_a_known_body_is_logged_by_the_scan()
    {
        // [EDGE-size-set-installed-bodies-4] The reason is said: the scan logs each folder named like a known body.
        var rue = Mod("RUE", null, Group("Chest", 0, new Opt("A", (Top, "x/a.mdl"))));
        var other = Sized();
        Assert.Equal([("RUE", "Rue")], DerivedBodies.NamedLikeKnown([rue, other]));
        string scan = SourceText.Method("Proteus/Gui/SizeSetPanel.cs", "private void Scan(");
        int named = scan.IndexOf("DerivedBodies.NamedLikeKnown(bodies)", StringComparison.Ordinal);
        Assert.True(named > 0 && scan.IndexOf("log.Information(", named, StringComparison.Ordinal) > named);
    }

    private static SizeSetRefit.Piece WomensTop()
        => new("chara/equipment/e0231/model/c0201e0231_top.mdl", "_top", null, [(null, "top.mdl")], "Top", "Top", "0201");

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-23")]
    public void Men_flag_adds_only_known_mens_keys()
    {
        // [EDGE-size-set-installed-bodies-23] --men on a women's mod: the known men's bodies "for men", never a men's body
        // without a table, even one installed.
        var men = Mod("Gentleman Body", null, Group("Torso", 0, new Opt("A", (MenTop, "t/a.mdl"))));
        var installed = new List<BodyModIndex.Entry> { Sized(), men };
        var keys = SizeSetBatch.RunKeys([WomensTop()], ["mod:women:lavabod+"], men: true, installed: installed);
        Assert.Contains("mod:women:lavabod+", keys);
        Assert.Contains("tbse" + SizeSetRefit.AcrossSuffix, keys);
        Assert.DoesNotContain(keys, k => k.StartsWith("mod:men:", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-26")]
    public void Derived_key_naming_a_known_body_is_offered_but_not_installed()
    {
        // [EDGE-size-set-installed-bodies-26] In the harness: offered by its race, not installed — so "not-installed".
        var rue = Mod("Rue", null, Group("Chest", 0, new Opt("A", (Top, "x/a.mdl"))));
        var listed = SizeSetBatch.AskedListed(["mod:women:rue"], [rue]);
        var offered = SizeSetRefit.Offered(SizeSetRefit.Basis([WomensTop()]), listed, installed: [rue]);
        Assert.Contains(offered, c => c.Key == "mod:women:rue");
        Assert.False(SupportedBodies.Installed("mod:women:rue", [rue]));
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-35")]
    public void Known_only_runs_derive_nothing()
    {
        // [EDGE-size-set-installed-bodies-35] "all --men" and a known-only harness refit: no body without a table worked
        // out, though one is installed.
        var installed = new List<BodyModIndex.Entry> { Sized("Never Read"), Bibo() };
        int before = DerivedBodies.Derivations;
        var asked = SizeSetBatch.ParseKeys("all", out _)!;
        var keys = SizeSetBatch.RunKeys([WomensTop()], asked, men: true, installed: installed);
        SizeSetBatch.BodyModsOf(keys.Select(k => k.Replace(SizeSetRefit.AcrossSuffix, "", StringComparison.Ordinal)), installed);
        foreach (string k in keys) SupportedBodies.Installed(k.Replace(SizeSetRefit.AcrossSuffix, "", StringComparison.Ordinal), installed);
        SizeSetRefit.Offered(SizeSetRefit.Basis([WomensTop()]), SizeSetBatch.AskedListed(["rue", "bibo"], installed), installed: installed);
        Assert.Equal(before, DerivedBodies.Derivations);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-36")]
    [Trait("Plan", "AC-size-set-installed-bodies-3")]
    public void Chest_entries_under_a_build_still_follow_the_default_family()
    {
        // [EDGE-size-set-installed-bodies-36] [AC-size-set-installed-bodies-3] NIRÆ's layout: its Chest group starts on
        // "Large Round", but each entry is filed under the build ("Curvy"). Three families of two sizes tie, so the
        // default's family (Round: M, L) wins — not the first (Champagne: XS, S).
        string root = Path.Combine(modsRoot, "Nirae Like");
        Directory.CreateDirectory(root);
        string[] names = ["Champagne XS", "Champagne S", "Small Perky", "Medium Perky", "Medium Round", "Large Round"];
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            "{ \"FileVersion\": 4, \"Name\": \"Nirae Like\", \"DefaultData\": { \"Files\": {}, \"FileSwaps\": {}, \"Manipulations\": [] }, "
          + "\"Groups\": [ " + Group("Chest", 5, names.Select(n => new Opt(n, (Top, "files/top.mdl"))).ToArray()) + " ] }");
        var entry = new BodyModIndex.Entry("Nirae Like", "Nirae Like", new BodySizeCatalog(root,
            names.Select(n => new BodyOption("Chest", "Curvy", n, "files\\top.mdl|" + n, Top, "_top")).ToList()));
        var top = SupportedBodies.Of("mod:women:nirae like", "_top", false, [entry])!;
        Assert.Equal(["M", "L"], top.Sizes.Select(s => s.Name));
        Assert.Equal(["files\\top.mdl|Medium Round", "files\\top.mdl|Large Round"], top.Sizes.Select(s => s.Rel));
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-3")]
    public void Spelled_out_extra_sizes_are_one_family_with_the_rest()
    {
        // [AC-size-set-installed-bodies-3] "X-Small" and "Extra Large" are XS and XL of the same family as "Small" —
        // not a family of their own that loses.
        var body = Mod("Spelled", null, Group("Chest", 0,
            new Opt("X-Small Erect", (Top, "c/xs.mdl")), new Opt("Small Erect", (Top, "c/s.mdl")), new Opt("Medium Erect", (Top, "c/m.mdl")),
            new Opt("Large Erect", (Top, "c/l.mdl")), new Opt("Extra Large Erect", (Top, "c/xl.mdl"))));
        var top = SupportedBodies.Of("mod:women:spelled", "_top", false, [body])!;
        Assert.Equal(["XS", "S", "M", "L", "XL"], top.Sizes.Select(s => s.Name));
        Assert.Equal("erect", DerivedBodies.Family("X-Large Erect"));
    }
}
