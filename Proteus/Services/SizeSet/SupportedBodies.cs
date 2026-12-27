using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// The body mods a mod author can add every size of in one go (<see cref="SizeSetRefit"/>), and which of each mod's
/// options those sizes are. Nine bodies have a table of their own here — the mod packer's (<c>modpacker/refit.py</c>),
/// carried over so a size made here is the size the packer makes, under the same option name: Neolithe alone has 114
/// chests, and "every size" of it has to mean the four a pack offers, not all of them. Each is found among the installed
/// mods by its FILES (<see cref="Find"/>), never by folder name — Penumbra lets a player name a mod's folder anything at
/// import.
/// <para/>
/// Every other installed body mod is offered too, with a bounded table read off its own options
/// (<see cref="DerivedBodies"/>), keyed by its folder. The lookups that take the installed list
/// (<see cref="Of(string, string, bool, IReadOnlyList{BodyModIndex.Entry})"/>, <see cref="Installed"/>) answer a known key
/// exactly as the table does and never build a derived one; a derived key only through <see cref="DerivedBodies.Resolve"/>.
/// </summary>
internal static class SupportedBodies
{
    /// <summary>One size of a body: the option name it is saved under, and the models it is made on.</summary>
    /// <param name="Name">The size as the option names it, after the body: "S", "WC", "Medium"; "" for a body of one size,
    /// whose option is the body's name alone.</param>
    /// <param name="Rel">The model of the garment's own slot, relative to the body mod.</param>
    /// <param name="LegsRel">For a chest garment, the legs its hem moves onto, in the same body mod; null for none.</param>
    /// <param name="NudeRel">For a men's legs size, the same body's nude smallclothes legs: fitted instead when the SFW
    /// ones match too little of a women's body made nude (see <see cref="CrossSexRefit.TakesNude"/>); null for none.</param>
    /// <param name="HemLegsRel">For a chest size with no legs of its own (<paramref name="LegsRel"/> null), the legs it is
    /// worn with all the same: where a chest garment's hem goes across body mods (<see cref="SizeSetRefit.HemRel"/>).
    /// Never a size for a legs piece or a shoe, which keep the author's there; null for none.</param>
    internal sealed record Size(string Name, string Rel, string? LegsRel, string? NudeRel = null, string? HemLegsRel = null);

    /// <summary>One body's sizes for one slot.</summary>
    /// <param name="Key">What the author ticks; the same for a body's plain and YAS sizes.</param>
    /// <param name="Label">The body in an option name: "Rue" makes "Rue S".</param>
    /// <param name="Slot">"_top" or "_dwn".</param>
    /// <param name="Yas">Weighted to Yet Another Skeleton.</param>
    /// <param name="Family">
    /// A garment made on this very body mod takes its sizes from the option it was made on rather than from
    /// <see cref="Sizes"/>: a top made on Neolithe's SFW Almond XS gets Almond S, M and L, not the NSFW sizes the table
    /// falls back to. Neolithe files its sizes as one name with the size at the end, which is what makes that possible.
    /// </param>
    /// <param name="Race">The race its models are (<c>"0201"</c>, <c>"0101"</c>): only a garment of that race is refitted
    /// onto it.</param>
    /// <param name="Dir">The one installed body mod this table is of — a body without a table of its own
    /// (<see cref="DerivedBodies"/>), found by that folder alone; null for the known tables, found by their files.</param>
    internal sealed record Body(string Key, string Label, string Slot, bool Yas, IReadOnlyList<Size> Sizes,
                                bool Family = false, string Race = "0201", string? Dir = null);

    /// <summary>A body the size set lists: a known one, or an installed body mod without a table.</summary>
    /// <param name="From">For a body without a table, which of its options each size is taken from (the row's tooltip);
    /// null for a known one.</param>
    internal sealed record Listed(string Key, string Label, bool Male, IReadOnlyList<string>? From = null);

    /// <summary>Every known body, in the table's order: what the headless run starts from.</summary>
    internal static IReadOnlyList<Listed> CuratedListed => Choices.Select(c => new Listed(c.Key, c.Label, c.Male)).ToList();

    /// <summary>
    /// The bodies installed, as the size set lists them: the known women's (table order), the women's without a table (by
    /// label, case aside), the known men's, the men's without a table. Builds every derived table: the panel's scan, on a
    /// worker; never the headless run, which builds only the ones asked for.
    /// </summary>
    internal static IReadOnlyList<Listed> InstalledList(IReadOnlyList<BodyModIndex.Entry> installed)
    {
        var derived = DerivedBodies.All(installed);
        var list = new List<Listed>();
        foreach (bool male in new[] { false, true })
        {
            list.AddRange(Choices.Where(c => c.Male == male && Installed(c.Key, installed)).Select(c => new Listed(c.Key, c.Label, male)));
            list.AddRange(derived.Where(d => d.Male == male).OrderBy(d => d.Label, StringComparer.OrdinalIgnoreCase)
                                 .Select(d => new Listed(d.Key, d.Label, male, d.From)));
        }
        return list;
    }

    /// <summary>
    /// Keys in the order the size set runs them: the known ones in the table's order, then the derived women's, then the
    /// derived men's, each by folder, case aside — the panel's order, so Studio and CLI break ties alike.
    /// </summary>
    internal static List<string> Ordered(IEnumerable<string> keys)
    {
        var all = keys.Distinct(StringComparer.Ordinal).ToList();
        var known = Choices.Select(c => c.Key).Where(all.Contains);
        var derived = all.Where(DerivedBodies.IsKey)
                         .OrderBy(k => DerivedBodies.RaceOf(k) == "0101")
                         .ThenBy(DerivedBodies.LabelOf, StringComparer.OrdinalIgnoreCase);
        return [.. known, .. derived];
    }

    /// <summary>The bodies an author can choose, in the order their sizes are added to a group: women's, then men's.</summary>
    internal static readonly IReadOnlyList<(string Key, string Label, bool Male)> Choices =
    [
        ("neolithe", "Neolithe", false),
        ("bibo", "Bibo", false),
        ("rue", "Rue", false),
        ("yab", "YAB", false),
        ("yab-buff", "YAB Buff", false),
        ("tre", "Tre", false),
        ("rosaline", "Rosaline", false),
        ("tbse", "TBSE", true),
        ("tbse-x", "TBSE-X", true),
    ];

    /// <summary>What a size is saved as: "Rue S", or the body alone for a body of one size ("TBSE").</summary>
    internal static string OptionName(Body body, Size size)
        => size.Name.Length > 0 ? body.Label + " " + size.Name : body.Label;

    private static readonly string[] Words = ["small", "medium", "large"];
    private static readonly string[] Letters = ["S", "M", "L"];

    private static string Word(string letter) => letter switch { "S" => "small", "M" => "medium", "L" => "large", _ => "" };

    // Neolithe's plain NSFW chest, the fallback when a garment was not made on Neolithe; its legs by size word.
    private const string NeoChest = "default chest - smallclothes/nsfw {0}.mdl";
    private const string NeoLegs = "default legs - smallclothes/sfw {0}.mdl";

    // Rue+ and Yet Another Body+ file every size as c0201e0000_top.mdl in a folder of its own. Their hips do not change
    // with the chest size, so one legs option, Watermelon Crushers A, serves them all.
    private const string HsChest = "files/chest - smallclothes/{0}/chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string HsLegs = "files/legs - smallclothes/{0}/chara/equipment/e0000/model/c0201e0000_dwn.mdl";

    // Tre's NSFW chests and Gen A legs: Neolithe's SFW legs are cut differently at the crotch from Tre's SFW legs and are
    // refused; they pair with Gen A. Tre has no Small legs, so S and M go to Medium. Its YAS release is a mod of its own
    // and numbers its folders differently.
    private static readonly Dictionary<string, string> TreChest = new()
    {
        ["S"] = "common/17/c0201e0000_top.mdl", ["M"] = "common/18/c0201e0000_top.mdl", ["L"] = "common/19/c0201e0000_top.mdl",
    };
    private static readonly Dictionary<string, string> TreLegs = new()
    {
        ["S"] = "common/28/c0201e0000_dwn.mdl", ["M"] = "common/28/c0201e0000_dwn.mdl", ["L"] = "common/23/c0201e0000_dwn.mdl",
    };
    private static readonly Dictionary<string, string> TreYasChest = new()
    {
        ["S"] = "files/common/3/c0201e0000_top.mdl", ["M"] = "files/common/4/c0201e0000_top.mdl",
        ["L"] = "files/common/5/c0201e0000_top.mdl",
    };
    private static readonly Dictionary<string, string> TreYasLegs = new()
    {
        ["S"] = "files/common/15/c0201e0000_dwn.mdl", ["M"] = "files/common/15/c0201e0000_dwn.mdl",
        ["L"] = "files/common/10/c0201e0000_dwn.mdl",
    };

    // Bibo+'s Nude chest; its Type A legs pair with Neolithe's completely where its SFW Undies are cut differently. Its
    // hips do change with size.
    private const string BiboChest = "breasts - small clothes/nude - {0}/chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string BiboLegs = "bottoms - small clothes/type a - {0}/chara/equipment/e0000/model/c0201e0000_dwn.mdl";

    // Rosaline's Medium, Large and Coconut chests, in that order — the order their options are added in — and the
    // Vagina A legs under its "Hip Dips" heading (the user's choice; the same name is listed again under "Round Hips",
    // common/21), worn under every one. Its folders are numbered like Tre's YAS release — files/common/5 is both
    // Rosaline's Medium chest and YAS Tre's Large one — so Find tells them apart by name.
    private static readonly (string Name, string Rel)[] RosalineChest =
    [
        ("M", "files/common/5/c0201e0000_top.mdl"),
        ("L", "files/common/6/c0201e0000_top.mdl"),
        ("Coconut", "files/common/7/c0201e0000_top.mdl"),
    ];
    private const string RosalineLegs = "files/common/13/c0201e0000_dwn.mdl";

    // The men's bodies: one chest each (Midlander, which Miqo'te, Au Ra, Elezen and Viera men share) and their SFW legs.
    // Neither has chest sizes; TBSE-X's many legs are crotches, not sizes, and only SFW is offered. Women's legs made on a
    // nude body (LavaBod+, Bibo+'s Types) have crotch skin TBSE's SFW legs draw underwear over: those are fitted to its
    // Gen A legs instead, saved under the same "TBSE" option. TBSE-X's SFW legs match them less still (62% of Bibo+'s
    // Type C, refused outright for coverage), so they are fitted to its Flaccid M A legs, saved under "TBSE-X".
    private const string TbseChest = "common/1/c0101e0000_top.mdl";
    private const string TbseLegs = "p2/step 6- smallclothes options/sfw/chara/equipment/e0000/model/c0101e0000_dwn.mdl";
    private const string TbseNudeLegs = "p2/step 6- smallclothes options/gen a/chara/equipment/e0000/model/c0101e0000_dwn.mdl";
    private const string TbseXChest =
        "p1/torso/m midlander miqo'te au'ra elezen viera/chara/equipment/e0000/model/c0101e0000_top.mdl";
    private const string TbseXLegs = "p1/legs (smallclothes legs)/sfw/chara/equipment/e0000/model/c0101e0000_dwn.mdl";
    private const string TbseXNudeLegs =
        "p1/legs (smallclothes legs)/flaccid m a/chara/equipment/e0000/model/c0101e0000_dwn.mdl";

    private static Body Chests(string key, string label, bool yas, Func<string, string> chest, Func<string, string?> legs,
                               bool family = false)
        => new(key, label, "_top", yas, Letters.Select(s => new Size(s, chest(s), legs(s))).ToList(), family);

    /// <summary>The known tables, every body, slot and rig.</summary>
    internal static IReadOnlyList<Body> Tables => All;

    private static readonly Body[] All =
    [
        // ── chest garments ──
        new("neolithe", "Neolithe", "_top", false,
            // Neolithe has no XS legs: the XS chest is worn with the Small hips.
            [new Size("XS", string.Format(NeoChest, "xs"), null, HemLegsRel: string.Format(NeoLegs, "small")),
             ..Letters.Select(s => new Size(s, string.Format(NeoChest, s.ToLowerInvariant()), string.Format(NeoLegs, Word(s))))],
            Family: true),
        Chests("bibo", "Bibo", false, s => string.Format(BiboChest, Word(s)), s => string.Format(BiboLegs, Word(s))),
        Chests("rue", "Rue", false, s => string.Format(HsChest, Word(s)),
               _ => string.Format(HsLegs, "watermelon crushers - a")),
        Chests("rue", "Rue", true, s => string.Format(HsChest, "yiggle - " + Word(s)),
               _ => string.Format(HsLegs, "yiggle - watermelon crushers - a")),
        Chests("yab", "YAB", false, s => string.Format(HsChest, Word(s)),
               _ => string.Format(HsLegs, "watermelon crushers - a")),
        Chests("yab", "YAB", true, s => string.Format(HsChest, "yiggle - " + Word(s)),
               _ => string.Format(HsLegs, "yiggle - watermelon crushers - a")),
        Chests("yab-buff", "YAB Buff", false, s => string.Format(HsChest, "buff - " + Word(s)),
               _ => string.Format(HsLegs, "watermelon crushers - a")),
        Chests("yab-buff", "YAB Buff", true, s => string.Format(HsChest, "yiggle - buff - " + Word(s)),
               _ => string.Format(HsLegs, "yiggle - watermelon crushers - a")),
        Chests("tre", "Tre", false, s => TreChest[s], s => TreLegs[s]),
        Chests("tre", "Tre", true, s => TreYasChest[s], s => TreYasLegs[s]),
        new("rosaline", "Rosaline", "_top", false,
            RosalineChest.Select(c => new Size(c.Name, c.Rel, RosalineLegs)).ToList()),

        // ── legs garments: sized the way legs mods name them — Rue and YAB by their hips, Tre by its two sizes ──
        new("neolithe", "Neolithe", "_dwn", false,
            Letters.Select(s => new Size(s, string.Format(NeoLegs, Word(s)), null)).ToList(), Family: true),
        new("bibo", "Bibo", "_dwn", false, Letters.Select(s => new Size(s, string.Format(BiboLegs, Word(s)), null)).ToList()),
        new("rue", "Rue", "_dwn", false, [new Size("WC", string.Format(HsLegs, "watermelon crushers - a"), null)]),
        new("rue", "Rue", "_dwn", true, [new Size("WC", string.Format(HsLegs, "yiggle - watermelon crushers - a"), null)]),
        new("yab", "YAB", "_dwn", false,
            [new Size("WC", string.Format(HsLegs, "watermelon crushers - a"), null),
             new Size("SC", string.Format(HsLegs, "skull crushers - a"), null)]),
        new("yab", "YAB", "_dwn", true,
            [new Size("WC", string.Format(HsLegs, "yiggle - watermelon crushers - a"), null),
             new Size("SC", string.Format(HsLegs, "yiggle - skull crushers - a"), null)]),
        new("tre", "Tre", "_dwn", false, [new Size("Medium", TreLegs["M"], null), new Size("Large", TreLegs["L"], null)]),
        new("tre", "Tre", "_dwn", true, [new Size("Medium", TreYasLegs["M"], null), new Size("Large", TreYasLegs["L"], null)]),
        new("rosaline", "Rosaline", "_dwn", false, [new Size("", RosalineLegs, null)]),

        // ── men's ──
        new("tbse", "TBSE", "_top", false, [new Size("", TbseChest, TbseLegs)], Race: "0101"),
        new("tbse", "TBSE", "_dwn", false, [new Size("", TbseLegs, null, TbseNudeLegs)], Race: "0101"),
        new("tbse-x", "TBSE-X", "_top", false, [new Size("", TbseXChest, TbseXLegs)], Race: "0101"),
        new("tbse-x", "TBSE-X", "_dwn", false, [new Size("", TbseXLegs, null, TbseXNudeLegs)], Race: "0101"),
    ];

    /// <summary>A body's sizes for one slot, plain or YAS; null when the table has none (YAB Buff has no legs of its own).</summary>
    internal static Body? Of(string key, string slot, bool yas)
        => All.FirstOrDefault(b => b.Key == key && b.Slot == slot && b.Yas == yas);

    /// <summary>
    /// The same for any key the size set takes: a known one exactly as <see cref="Of(string, string, bool)"/> (the very
    /// same table, nothing derived); a derived one's table when its body mod is installed and its rig is
    /// <paramref name="yas"/> — a body without a table has one table, tagged with its real rig.
    /// </summary>
    internal static Body? Of(string key, string slot, bool yas, IReadOnlyList<BodyModIndex.Entry> installed)
        => !DerivedBodies.IsKey(key) ? Of(key, slot, yas)
         : DerivedBodies.Resolve(key, installed)?.Of(slot) is { } table && table.Yas == yas ? table : null;

    /// <summary>A body's table for a slot whatever its rig: plain first. For what only asks which race, whether it is
    /// there, or which mod it is.</summary>
    internal static Body? AnyRig(string key, string slot, IReadOnlyList<BodyModIndex.Entry> installed)
        => Of(key, slot, false, installed) ?? Of(key, slot, true, installed);

    /// <summary>
    /// The installed mod holding <paramref name="body"/>: the one whose options carry most of its sizes, and of two that
    /// carry as many — an old version left installed beside a new one — the later by name. Null when none has any.
    /// <para/>
    /// The legs a chest's hem goes to count too: a path as plain as TBSE's <c>common/1/c0101e0000_top.mdl</c> may well be
    /// some other mod's, but not together with TBSE's legs.
    /// <para/>
    /// Files alone cannot tell every body apart: Rue+ and Yet Another Body+ file their sizes under the very same paths,
    /// and Neolithe's YAS release copies the plain one's. So among the mods holding the files, one whose name says which
    /// body it is (<see cref="NameHints"/>) comes first, then one whose name says YAS exactly when the body is YAS — never
    /// Neolithe's YAS release for its plain sizes — and only then the count.
    /// </summary>
    internal static BodyModIndex.Entry? Find(Body body, IEnumerable<BodyModIndex.Entry> installed)
    {
        // A body without a table is its own mod, by folder: never another mod holding the same files.
        if (body.Dir != null)
            return installed.FirstOrDefault(e => string.Equals(e.Dir, body.Dir, StringComparison.OrdinalIgnoreCase));
        var wanted = body.Sizes.SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>()
                         .Select(RefitCore.Normal).ToHashSet(StringComparer.Ordinal);
        var hints = NameHints.GetValueOrDefault(body.Key, []);
        bool Says(BodyModIndex.Entry e, string word) => e.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
                                                        || e.Dir.Contains(word, StringComparison.OrdinalIgnoreCase);
        return installed.Select(e => (Entry: e, Count: e.Catalog.Options
                                                          .Select(o => RefitCore.Normal(o.Rel))
                                                          .Where(wanted.Contains).Distinct().Count()))
                        .Where(m => m.Count > 0)
                        .OrderByDescending(m => hints.Any(h => Says(m.Entry, h)))
                        .ThenByDescending(m => Says(m.Entry, "yas") == body.Yas)
                        .ThenByDescending(m => m.Count)
                        .ThenByDescending(m => m.Entry.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(m => m.Entry)
                        .FirstOrDefault();
    }

    /// <summary>
    /// Words a body's mod is usually named with, for telling apart mods that hold the same files (see <see cref="Find"/>).
    /// Only a tie-break among mods that DO hold the body's files, so a loose word — "tre" — cannot pull in an outfit.
    /// </summary>
    internal static readonly Dictionary<string, string[]> NameHints = new(StringComparer.Ordinal)
    {
        ["neolithe"] = ["neolithe"],
        ["bibo"] = ["bibo"],
        ["rue"] = ["rue"],
        ["yab"] = ["yet another body", "yab"],
        ["yab-buff"] = ["yet another body", "yab"],
        ["tre"] = ["tre"],
        ["rosaline"] = ["rosaline"],
        ["tbse"] = ["body se", "tbse"],
        ["tbse-x"] = ["se-x", "tbse-x", "tbsex"],
    };

    /// <summary>
    /// The installed mods that ARE one of the supported bodies of <paramref name="race"/> — the one <see cref="Find"/>
    /// takes for each body, both slots, plain and YAS — by folder, case-insensitively. Any other installed mod that
    /// replaces a body model (lingerie, a YAS re-release beside the plain body) is no body the user chose (#47).
    /// </summary>
    internal static HashSet<string> Recognised(IReadOnlyList<BodyModIndex.Entry> installed, string race = "0201")
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var body in All.Where(b => b.Race == race))
            if (Find(body, installed) is { } e) dirs.Add(e.Dir);
        return dirs;
    }

    /// <summary>Whether any of a choice's sizes — chest or legs, plain or YAS — are in an installed mod; for a body without
    /// a table, whether its body mod is installed, of its key's sex and no known body's.</summary>
    internal static bool Installed(string key, IReadOnlyList<BodyModIndex.Entry> installed)
        => DerivedBodies.IsKey(key) ? DerivedBodies.Resolve(key, installed) != null
         : All.Any(b => b.Key == key && Find(b, installed) != null);

    /// <summary>
    /// <paramref name="body"/>'s sizes for a garment made on <paramref name="sourceRel"/>, when that is an option of
    /// the very same body mod and its file names its size at the end: the same family's other sizes — "sfw almond xs.mdl"
    /// gives "sfw almond s.mdl" and so on, legs "gen a small.mdl" gives "gen a large.mdl". Otherwise the table's own.
    /// A size the family does not have is left out by the caller, which finds no option for it.
    /// </summary>
    internal static IReadOnlyList<Size> SizesFor(Body body, string? sourceRel)
    {
        if (!body.Family || sourceRel == null || Template(sourceRel) is not { } template) return body.Sizes;
        return body.Sizes.Select(s => s with
        {
            Rel = template.Word ? string.Format(template.Pattern, Word(s.Name)) : string.Format(template.Pattern,
                                                                                               s.Name.ToLowerInvariant()),
        }).Where(s => s.Rel.Length > 0 && (!template.Word || Word(s.Name).Length > 0)).ToList();
    }

    /// <summary>
    /// A file name's size made a placeholder: <c>…/sfw almond xs.mdl</c> → <c>…/sfw almond {0}.mdl</c> by letter, or
    /// <c>…/gen a small.mdl</c> → <c>…/gen a {0}.mdl</c> by word. Null when the name ends in neither.
    /// </summary>
    internal static (string Pattern, bool Word)? Template(string rel)
    {
        rel = rel.Replace('\\', '/');
        int slash = rel.LastIndexOf('/');
        string folder = slash >= 0 ? rel[..(slash + 1)] : "";
        string name = rel[(slash + 1)..];
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        int space = stem.LastIndexOf(' ');
        if (space <= 0) return null;
        string head = stem[..space], last = stem[(space + 1)..].ToLowerInvariant();
        string pattern = folder + head.Replace("{", "{{").Replace("}", "}}") + " {0}" + ext;
        if (last is "xs" or "s" or "m" or "l" or "xl") return (pattern, false);
        if (Words.Contains(last)) return (pattern, true);
        return null;
    }

    /// <summary>
    /// The legs a chest size of the same family moves its hem to: the source's legs with their size word swapped —
    /// <c>sfw small.mdl</c> to <c>sfw large.mdl</c> for L. Null for a size with no legs word (XS) or legs whose name ends
    /// in none.
    /// </summary>
    internal static string? FamilyLegs(string sourceLegsRel, string size)
    {
        string word = Word(size);
        if (word.Length == 0 || Template(sourceLegsRel) is not { Word: true } template) return null;
        return string.Format(template.Pattern, word);
    }

    // ── a skinless piece placed on the "Made on" body by its option names (KAN-6) ──

    // "X-Large", "Extra Large" and the like made one word — only where the "x" or "extra" starts a word, so "Max Large"
    // stays "max" and "large". The x's before it come along: "XX-Large" is "xxlarge", which Multiplied refuses.
    private static readonly System.Text.RegularExpressions.Regex SizeFold =
        new(@"(?<![\p{L}\p{N}])(x*)(?:extra|x)[- ](large|small)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A name lower-cased with its spelled-out multipliers joined ("X-Large" → "xlarge"), as <see cref="SizeToken"/>
    /// reads it.</summary>
    internal static string FoldSizes(string name) => SizeFold.Replace(name.ToLowerInvariant(), "$1x$2");

    private static readonly System.Text.RegularExpressions.Regex Multiplied =
        new(@"^x{2,}(l|s|large|small)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The one size an option name gives — "XS", "S", "M", "L" or "XL" — or null when it gives none or more than one.
    /// Strict: a letter after an apostrophe is no size ("Women's" is not S), and a name with a digit or a repeated
    /// multiplier ("2XL", "XXL") gives none, there being no such size in the table to put it on.
    /// </summary>
    internal static string? SizeToken(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsDigit)) return null;
        string text = SizeFold.Replace(name.ToLowerInvariant(), "$1x$2");
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        int i = 0;
        while (i < text.Length)
        {
            if (!char.IsLetter(text[i])) { i++; continue; }
            int start = i;
            while (i < text.Length && char.IsLetter(text[i])) i++;
            string run = text[start..i];
            if (run.Length == 1 && start > 0 && text[start - 1] is '\'' or '’') continue;
            // A multiplier the fold could not join ("X-L", "X L"): which size it means is a guess.
            if (run == "x" || Multiplied.IsMatch(run)) return null;
            string? token = run switch
            {
                "xs" or "xsmall" => "XS",
                "s" or "small" => "S",
                "m" or "med" or "medium" => "M",
                "l" or "large" => "L",
                "xl" or "xlarge" => "XL",
                _ => null,
            };
            if (token != null) tokens.Add(token);
        }
        return tokens.Count == 1 ? tokens.First() : null;
    }

    /// <summary>Every size name the tables give (XS, S, M, L, WC, SC, Medium, Large, Coconut…), case aside.</summary>
    internal static readonly IReadOnlySet<string> AllSizeNames =
        All.SelectMany(b => b.Sizes).Select(s => s.Name).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // A digit next to a size word ("2XL", "3 XS"), or "size" before a number ("Size 1").
    private static readonly System.Text.RegularExpressions.Regex NumberedSize =
        new(@"\d\s*-?\s*x*(s|m|l|xs|xl|small|medium|large)(?![\p{L}])|(?<![\p{L}])size\s*\d",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether an option name says anything of a size at all — looser than <see cref="SizeToken"/>, which wants exactly one
    /// size it can place: a size word, any body's size name as a whole word ("WC", "Coconut"), a multiplied size ("XXL",
    /// "XX-Large"), a number with a size ("2XL", "Size 1"), or several sizes ("S/M"). What --made-on-size must never
    /// overrule (<see cref="SizeSetRefit.GivesSize"/>).
    /// </summary>
    internal static bool AnySizeWord(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (SizeToken(name) != null || NumberedSize.IsMatch(name)) return true;
        // A letter after an apostrophe is no size: "Women's" names no S.
        string unpossessed = System.Text.RegularExpressions.Regex.Replace(name, @"['’]\p{L}", " ");
        if (AllSizeNames.Any(n => HasWord(unpossessed, n))) return true;
        string text = SizeFold.Replace(name.ToLowerInvariant(), "$1x$2");
        int words = 0, i = 0;
        while (i < text.Length)
        {
            if (!char.IsLetter(text[i])) { i++; continue; }
            int start = i;
            while (i < text.Length && char.IsLetter(text[i])) i++;
            string run = text[start..i];
            if (run.Length == 1 && start > 0 && text[start - 1] is '\'' or '’') continue;
            if (run == "x" || Multiplied.IsMatch(run)) return true;
            if (run is "xs" or "xsmall" or "s" or "small" or "m" or "med" or "medium" or "l" or "large" or "xl" or "xlarge")
                words++;
        }
        return words > 0;
    }

    /// <summary>
    /// The size of <paramref name="table"/> an option name gives (KAN-6): the table size named so exactly ("WC",
    /// "Rue WC"), else the one size word it carries (<see cref="SizeToken"/>) when one size of the table has it. Null for
    /// none, and for a name of another body (<see cref="NamesOtherBody"/>).
    /// </summary>
    internal static Size? SizeNamed(string? name, Body table)
    {
        if (string.IsNullOrWhiteSpace(name) || NamesOtherBody(name, table.Key) != null) return null;
        string trimmed = name.Trim();
        var size = table.Sizes.FirstOrDefault(s => s.Name.Length > 0
                                                   && (string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase)
                                                       || string.Equals(OptionName(table, s), trimmed,
                                                                        StringComparison.OrdinalIgnoreCase)));
        if (size == null && SizeToken(trimmed) is { } token)
        {
            var byWord = table.Sizes.Where(s => SizeToken(s.Name) == token).ToList();
            if (byWord.Count == 1) size = byWord[0];
        }
        return size;
    }

    /// <summary>
    /// The label of another supported body than <paramref name="madeOnKey"/> an option name carries as a whole word or
    /// phrase — its label or a name hint ("Rue Small", "TBSE Large") — or null. A body whose hints the "Made on" body
    /// shares (YAB, YAB Buff) is not another body.
    /// </summary>
    internal static string? NamesOtherBody(string? name, string madeOnKey)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var own = NameHints.GetValueOrDefault(madeOnKey, []);
        // Longest word first: "TBSE-X Small" names TBSE-X, not the TBSE inside it.
        return Choices.Where(c => c.Key != madeOnKey
                                  && !NameHints.GetValueOrDefault(c.Key, []).Intersect(own, StringComparer.OrdinalIgnoreCase).Any())
                      .SelectMany(c => NameHints.GetValueOrDefault(c.Key, []).Prepend(c.Label).Select(word => (c.Label, Word: word)))
                      .OrderByDescending(w => w.Word.Length)
                      .FirstOrDefault(w => HasWord(name, w.Word)).Label;
    }

    /// <summary>Whether <paramref name="word"/> stands in <paramref name="text"/> with no letter or digit either side.</summary>
    internal static bool HasWord(string text, string word)
    {
        for (int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            int end = at + word.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The table of the body chosen under "Made on" for a slot and race: of the tables whose files the mod holds
    /// (<see cref="Find"/> on it alone), the one its name says (Rue+ and Yet Another Body+ file their sizes alike), then
    /// the one it holds most of, then one it holds whole (a renamed Rosaline is not YAS Tre, which shares a folder
    /// number), then one rigged like the garment, then the table's order. Null when it holds none.
    /// </summary>
    internal static Body? MadeOnTable(BodyModIndex.Entry madeOn, string slot, string race, bool yas)
    {
        var held = madeOn.Catalog.Options.Select(o => RefitCore.Normal(o.Rel)).ToHashSet(StringComparer.Ordinal);
        bool Says(string word) => madeOn.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
                                  || madeOn.Dir.Contains(word, StringComparison.OrdinalIgnoreCase);
        return All.Select((b, order) => (Body: b, Order: order))
                  .Where(t => t.Body.Slot == slot && t.Body.Race == race && Find(t.Body, [madeOn]) != null)
                  .Select(t =>
                  {
                      var files = t.Body.Sizes.SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>()
                                   .Select(RefitCore.Normal).Distinct(StringComparer.Ordinal).ToList();
                      int count = files.Count(held.Contains);
                      return (t.Body, t.Order, Held: count, Whole: count == files.Count);
                  })
                  .OrderByDescending(t => NameHints.GetValueOrDefault(t.Body.Key, []).Any(Says))
                  .ThenByDescending(t => t.Held)
                  .ThenByDescending(t => t.Whole)
                  .ThenByDescending(t => t.Body.Yas == yas)
                  .ThenBy(t => t.Order)
                  .Select(t => t.Body)
                  .FirstOrDefault();
    }

    /// <summary>Whether a model's bones are Yet Another Skeleton's — names the game's own skeleton has none of.</summary>
    internal static bool IsYas(IEnumerable<string> bones)
        => bones.Any(b => b.StartsWith("iv_", StringComparison.Ordinal) || b.StartsWith("ya_", StringComparison.Ordinal));
}
