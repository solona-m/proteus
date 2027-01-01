using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Test data that cannot live in the repository — other authors' body mods, content packs, the game's own files —
/// found through environment variables rather than paths on one machine:
/// <list type="bullet">
/// <item><c>PROTEUS_MODS</c>: the Penumbra mod folder (body mods such as Neolithe, Bibo+, Rue+).</item>
/// <item><c>PROTEUS_MODPACKS</c>: a folder of .pmp packs (Neolithe Piercings for Proteus.pmp).</item>
/// <item><c>PROTEUS_GAME</c>: the FFXIV install folder, the one holding <c>game\sqpack</c>.</item>
/// </list>
/// A test that needs any of it declares so with <see cref="LocalDataFactAttribute"/> or
/// <see cref="LocalDataTheoryAttribute"/>, and is reported SKIPPED, naming what is missing, wherever it is not there
/// (CI among them). It never returns early and passes: a test that quietly checks nothing looks like coverage.
/// <para/>
/// A need is <c>VARIABLE:relative/path</c>, or <c>VARIABLE</c> alone for the folder itself. The same string names
/// the file in the test body through <see cref="Path"/>.
/// </summary>
internal static class LocalData
{
    internal const string Mods = "PROTEUS_MODS";
    internal const string ModPacks = "PROTEUS_MODPACKS";
    internal const string Game = "PROTEUS_GAME";

    /// <summary>A solona-art checkout's root: its scripts/models.py checks the <c>--glb</c> dye export (KAN-41).</summary>
    internal const string SolonaArt = "PROTEUS_SOLONA_ART";

    /// <summary><c>PROTEUS_BULGE_REF</c>: the user's own copy of <c>lava_bulge.mdl</c>, the file the plugin embeds — only
    /// read, to prove the embedded copy is it byte for byte.</summary>
    internal const string BulgeReference = "PROTEUS_BULGE_REF";

    /// <summary><c>PROTEUS_TBSE_BULGE_REF</c>: the owner's TBSE bulge as she exported it (an FBX, one mesh "bulge 0.3") —
    /// only read, to generate and verify the embedded <c>tbse_bulge.json</c>.</summary>
    internal const string TbseBulgeReference = "PROTEUS_TBSE_BULGE_REF";

    /// <summary>The live Dalamud log, through the OS's own <c>APPDATA</c> rather than a <c>PROTEUS_*</c> variable: skipped
    /// wherever the game is not installed (CI included, where APPDATA is set but the file does not exist). Only ever read;
    /// it holds other people's names and private chat, so a test never prints its lines.</summary>
    internal const string DalamudLog = "APPDATA:XIVLauncher/dalamud.log";

    /// <summary>The game's data, under <see cref="Game"/>: what Lumina opens.</summary>
    internal const string GameData = Game + ":game/sqpack";

    /// <summary><c>PROTEUS_POSES</c>: copies of the owner's live pose dumps (<c>/proteus posedump</c> or the harness's
    /// <c>posedump</c>), one folder each; never committed (a dump lists local mod paths).</summary>
    internal const string Poses = "PROTEUS_POSES";

    /// <summary>The owner's idle stance (the coldcase2 dump of 2026-11-21, c0201 with IVCS bones).</summary>
    internal const string IdlePose = Poses + ":idle/pose.json";

    /// <summary>Captured through the harness in the knee standoff's Phase A: a fresh idle, sitting, sitting on the ground.</summary>
    internal const string IdleFreshPose = Poses + ":idle-fresh/pose.json";
    internal const string SitPose = Poses + ":sit/pose.json";
    internal const string GroundsitPose = Poses + ":groundsit/pose.json";

    /// <summary>The sample content pack, under <see cref="ModPacks"/>.</summary>
    internal const string PiercingsPack = ModPacks + ":Neolithe Piercings for Proteus.pmp";

    /// <summary>Miette's "Shift": heels with stockings to the thigh, a heeled foot of Bibo skin, made on YAB WC.</summary>
    internal const string ShiftPack = ModPacks + ":Shift.pmp";

    /// <summary>voidblood's "Dei Gratia" v1.0.1: an e9068 top fitted on the game's body but drawn with <c>_bibo.mtrl</c>
    /// skin, its chest skin cut away under the blouse — only an upper-chest patch left, its open edge above the bust.</summary>
    internal const string DeiGratiaPack = ModPacks + ":Dei Gratia v1.0.1.pmp";

    /// <summary>"[YAS] Muse+": a Bibo-layout body whose SFW legs options model boxers (<c>mt_c0201e0000_dwn_b.mtrl</c>,
    /// a sheet of their own) where the hips, butt and crotch skin would be — that skin is cut away under them.</summary>
    internal const string MusePack = ModPacks + ":[YAS] Muse+.pmp";

    /// <summary>Cultist's "[HS] Cultist - Peek-a-Bangs", installed: a long hair whose alternative strands are submeshes
    /// tagged <c>atrx_peek_*</c>, switched off by the mod's Atr settings (plan pick-hidden-parts). The Elezen install
    /// model, which Proteus has not edited; only ever read.</summary>
    internal const string PeekABangsElezen = Mods + ":[HS] Cultist - Peek-a-Bangs/files/install/elezen.mdl";

    /// <summary>red's "[HS] Beach Briefs (TBSE)" v3.1.0: e0194 legs made on The Body SE, whose own skin carries Gen A–D's
    /// penises each behind an IMC variant tag (<c>atr_dv_e…f</c> with <c>atr_dv_j</c>); its "Briefs" option turns
    /// <c>j</c> off and hides them all (plan genital-switches).</summary>
    internal const string BeachBriefsPack = ModPacks + ":Beach Briefs (TBSE) v3.1.0.pmp";

    /// <summary>Cressida's "Starlight Lingerie": lace on alpha-tested Dawntrail materials (the glb exporter's MASK case).</summary>
    internal const string StarlightLingeriePack = ModPacks + ":[♥ Cressida ♥] Starlight Lingerie.pmp";

    /// <summary>Solona's "Fireworks": e0485 top whose real maps sit in variant v0005 (v0001–v0003 hold 16×16 placeholders),
    /// all rows white, red and print only from the dye (the glb exporter's variant and default-dye case). A copy of
    /// solona-art's <c>out/fireworks/</c> pack in the <see cref="ModPacks"/> folder.</summary>
    internal const string FireworksPack = ModPacks + ":Fireworks - by Solona.pmp";

    /// <summary>Solona's "Chenille": a top (e6197, two dyeable materials) and a skirt (e6198, two more), the dye picker's
    /// two-item case (KAN-42): at 2048 the four exceed the dye budget, at 1024 they fit. A copy of solona-art's
    /// <c>out/chenille/</c> pack in the <see cref="ModPacks"/> folder.</summary>
    internal const string ChenillePack = ModPacks + ":Chenille - by Solona.pmp";

    /// <summary>Solona's "Frayed": a solid sweater on a transparency-flagged character.shpk material whose frayed cut edges
    /// are soft (in-between alpha along the cuts, no sheer region): the glb exporter's MASK-not-BLEND case (#158 QA).</summary>
    internal const string FrayedPack = ModPacks + ":Frayed - by Solona.pmp";

    /// <summary>Solona's "Jean Jacket": hard alpha cuts that a small <c>--max-texture</c> blurs (#158 QA).</summary>
    internal const string JeanJacketPack = ModPacks + ":Jean Jacket - by Solona.pmp";

    /// <summary>solona-art's <c>out/cristal/</c> pack: characterlegacy garments with an <c>_id</c>, one white dyeable
    /// material (the glb exporter's legacy default-dye case). Not the older 2024 <c>Cristal - by Solona.pmp</c>.</summary>
    internal const string CristalSitePack = ModPacks + ":Cristal - by Solona (solona-art).pmp";

    /// <summary>The six solona-art packs whose GLBs were over the site's 15 MiB cap before compact geometry (#157), copied
    /// from solona-art's <c>out/</c> folders.</summary>
    internal const string BlackRoseSitePack = ModPacks + ":Black Rose - by Solona (solona-art).pmp";
    internal const string ClockworkAlchemistSitePack = ModPacks + ":Clockwork Alchemist - by Solona (solona-art).pmp";
    internal const string FallenSitePack = ModPacks + ":Fallen - by Solona (solona-art).pmp";
    internal const string FarfallaSitePack = ModPacks + ":Farfalla - by Solona (solona-art).pmp";
    internal const string ReboundSitePack = ModPacks + ":Rebound - by Solona (solona-art).pmp";
    internal const string ValkyrieSitePack = ModPacks + ":Valkyrie - by Solona (solona-art).pmp";

    /// <summary>Bijeon's "Frost Veil Plus+": an invisible a0002 bracelet whose whole look is an item effect, in the v3 layout.</summary>
    internal const string FrostVeilPack = ModPacks + ":Frost Veil Plus+.pmp";

    /// <summary>Westlaketea's "MatCap Library" v1.1.0 (v3 layout): Single groups "Texture Slot A"/"B" switching
    /// <c>chara/common/texture/matcaplib_a|b.tex</c>, read by its own <c>characterreflection</c> materials in an
    /// off-by-default option. Read only — its textures are never copied into the repository or a mod.</summary>
    internal const string MatcapLibraryPack = ModPacks + ":MatCap Library.pmp";

    /// <summary>"BWM - Spike Heels with stockings - no strap", installed: an e0666 Feet piece whose "Stocking Toggle"
    /// Single group switches <c>atr_sv_a</c> by an <c>Imc</c> edit (On 1023, Off 1022) beside a same-set <c>Eqp</c>.</summary>
    internal const string ImcToggleMod = Mods + ":BWM - Spike Heels with stockings - no strap";

    /// <summary>"Neolithe Piercings Empyrean Ring Proteus": Neolithe Piercings (Empyrean Ring) imported as content —
    /// chest pieces on the right ring, legs on the left, both under <c>chest/</c> and <c>legs/</c> off a game path, with
    /// a "Chest piercings" (RFinger) and a "Legs piercings" (LFinger) <c>Imc</c> group on set 103.</summary>
    internal const string NeolitheRingMod = Mods + ":Neolithe Piercings Empyrean Ring Proteus";

    /// <summary>"LM Stryx Rainbow", installed: physics hair for c0201, hairstyles 133 and 168, its h0168 materials
    /// <c>_hir_b</c> (default group) and <c>_hir_c</c> (<c>common/1</c>, shared with h0133); the source carries Proteus's
    /// hat fit. The mod whose ports showed the bald spot at the back of the head (2026-11-05). Only ever read, or copied.</summary>
    internal const string StryxMod = Mods + ":LM Stryx Rainbow";

    /// <summary>"Yet Another Body+" 4.2.0 (tmi), installed: a Bibo-layout body whose "Skin Materials" options (Matte,
    /// Pores, Oily; Off ships no files) redirect <c>mt_c0201b0001_bibo.mtrl</c> (and per-race bibo materials) naming the
    /// mod-invented <c>chara/bibo_mid_*.tex</c>, and whose Smallclothes models declare that material. Only ever read.</summary>
    internal const string YabMod = Mods + ":hs-Yet Another Body+-4.2.0-tmi";

    /// <summary>"clia skin - by solona", installed: default data supplying <c>chara/bibo_mid_base|mask|norm.tex</c> and
    /// the c0201 bibo material — the mod the design-restore sweep held off on 2026-11-07, leaving the body invisible.</summary>
    internal const string CliaMod = Mods + ":clia skin - by solona";

    /// <summary>Applenzo's "[Holo] Sarelle Outfit V1.4.1op", installed: a dress split at the waist between an e0628 top
    /// and legs (<c>mt_c0201e0628_top_dress.mtrl</c> in both), double-sided, the two edges coincident and weighted alike;
    /// tops on Tre, YAB, Rue, LavaBod, legs on Bibo+, YAB, Rue — three waists (main, Rue, Gen 3). Only ever read.</summary>
    internal const string SarelleMod = Mods + ":[Holo] Sarelle Outfit V1.4.1op";

    /// <summary>"[YAS] Tre" 5.5.3 (8xB), installed: the body Sarelle's tops are made on. Only ever read.</summary>
    internal const string TreMod = Mods + ":hs-[YAS] Tre-5.5.3-8xB";

    /// <summary>"Bibo+", installed: the body Sarelle's "bibo l" legs read as made on (Type A - Large). Only ever read.</summary>
    internal const string BiboPlusMod = Mods + ":Bibo+";

    /// <summary>"Rue+" 2.2.7 (y0f), installed: the body of Sarelle's Rue waist. Only ever read.</summary>
    internal const string RueMod = Mods + ":hs-Rue+-2.2.7-y0f";

    /// <summary>"Starlight - by Solona", installed: the Valentione Skirt (e0145 dwn), coarse stockings over the author's
    /// equally coarse skin pressed in under the stocking band, made on Tight&amp;Firm Gen2 Large. Only ever read.</summary>
    internal const string StarlightMod = Mods + ":Starlight - by Solona";

    /// <summary>Tight&amp;Firm Gen2 (the NSFW installer), installed: the body the Valentione Skirt was made on (hip size
    /// large). Only ever read.</summary>
    internal const string TightFirmMod = Mods + ":tight&firmgen2body-nsfw-installer";

    /// <summary>"Rosaline" 1.1.2 (hM5N), installed: the Valentione Skirt's Rosaline size (HIP DIPS · Vagina A). Only ever
    /// read.</summary>
    internal const string RosalineMod = Mods + ":hs-Rosaline-1.1.2-hM5N";

    /// <summary>"Neolithe [ALL IN ONE]", installed: the body Slay Ride's top was made on (SFW Almond XS). Only ever
    /// read.</summary>
    internal const string NeolitheMod = Mods + ":Neolithe [ALL IN ONE]";

    /// <summary>"Starlight Tunic TF3 L", installed: a gen3 top whose own skin mesh carries a sculpted bust, made on the
    /// [Cry] AB Body's FreyjaAF Large (plan skin-swap-feet-only). Only ever read.</summary>
    internal const string StarlightTunicMod = Mods + ":Starlight Tunic TF3 L";

    /// <summary>"Geometric - by Solona", installed: its skirt reads beside "fix pubes" (made-on-reading's second trigger).
    /// Only ever read.</summary>
    internal const string GeometricMod = Mods + ":Geometric - by Solona";

    /// <summary>"fix pubes", installed: default data redirecting one <c>c0201e0000_dwn.mdl</c> — a one-size copy of a Bibo+
    /// legs size. Only ever read.</summary>
    internal const string FixPubesMod = Mods + ":fix pubes";

    /// <summary>"[Cry] AB Body [Body][DT] v2.0.9", installed: a gen3 body with the FreyjaAF sizes, the Starlight Tunic's
    /// made-on body. Only ever read.</summary>
    internal const string CryAbBodyMod = Mods + ":[Cry] AB Body [Body][DT] v2.0.9";

    /// <summary>"Slay Ride - by Solona" (renamed from "Slay Ride"), installed: a strapless bodice with a fur trim of alpha
    /// cards rooted in the chest, made on Neolithe SFW Almond XS — the layer order sank its bodice into Rue+'s bigger
    /// breasts. Only ever read.</summary>
    internal const string SlayRideMod = Mods + ":Slay Ride - by Solona";

    /// <summary><c>PROTEUS_HEM_SCAN_OUT</c>: a folder the tucked-hem corpus scan writes <c>hem-scan.tsv</c> into (plan
    /// hem-legs-tuck); the outcome check samples that TSV. On demand only.</summary>
    internal const string HemScanOut = "PROTEUS_HEM_SCAN_OUT";

    /// <summary><c>PROTEUS_HEM_OUTCOME</c>: a work folder for the tucked-hem outcome check's refits (plan hem-legs-tuck).
    /// On demand only, run after the corpus scan.</summary>
    internal const string HemOutcome = "PROTEUS_HEM_OUTCOME";

    /// <summary><c>PROTEUS_SLAY_DIR</c>: a size set's <c>Body Retarget</c> folder of Slay Ride made by this build (a work copy
    /// remade with the refit CLI's <c>--size-set</c>), read by the on-demand Slay Ride diagnostics.</summary>
    internal const string SlayRideNow = "PROTEUS_SLAY_DIR";

    /// <summary><c>PROTEUS_ROMPER_DIR</c>: Romper's source pack unzipped and sized by this build's refit CLI
    /// (<c>--size-set … --men</c>), outside solona-art, read by the on-demand skin-uv-tiles acceptance check.</summary>
    internal const string RomperNow = "PROTEUS_ROMPER_DIR";

    /// <summary><c>PROTEUS_SLAY_MARGINLESS</c>: the same, made by this build with <c>--tune NoRootedCoverMargin</c>.</summary>
    internal const string SlayRideMarginless = "PROTEUS_SLAY_MARGINLESS";

    /// <summary><c>PROTEUS_SLAY_FRESH</c>: the same, made by a build before slay-ride-bust-clip (or this one with every new
    /// rule off: <see cref="GenitalSwitchesTests.HeldRulesOff"/>).</summary>
    internal const string SlayRideFresh = "PROTEUS_SLAY_FRESH";

    /// <summary><c>PROTEUS_SLAY_BEFORE</c>: the snapshot of the installed Slay Ride taken before its sizes were regenerated
    /// (<c>before.json</c>: every file's SHA-256 and the brush record), for the one-shot check after.</summary>
    internal const string SlayRideBefore = "PROTEUS_SLAY_BEFORE";

    /// <summary><c>PROTEUS_SLAY_PHASE4_BACKUP</c>: the folder the installed Slay Ride's listed models were backed up to before
    /// they were replaced (each at its mod-relative path), for the one-shot check that each replacement measures better.</summary>
    internal const string SlayRidePhase4Backup = "PROTEUS_SLAY_PHASE4_BACKUP";

    /// <summary>"LavaBod+" 2.2, installed: chest sizes in plain ("Sugar", <c>common/8</c>, on <c>j_mune</c>) and YAS
    /// ("Yiggle - Sugar", <c>common/36</c>, on <c>iv_c_mune</c>) versions, every option under the file-less "Omit"
    /// heading. Only ever read.</summary>
    internal const string LavaBodMod = Mods + ":LavaBod+ 2.2";

    /// <summary>"[SB] Catcraft's Midnight Mirage for Tre", packed: a top (e6125) made on YAS Tre, whose LavaBod size made
    /// by the Studio put its skin on <c>j_mune</c> and left a cloth part on <c>iv_c_mune</c>. Only ever read.</summary>
    internal const string MidnightMiragePack = ModPacks + ":[SB] Catcraft's Midnight Mirage for Tre.pmp";

    /// <summary>"charmed - by solona", installed: the Enaretos bracelet (a0153 wrs). A Single group "Enaretos Bracelet" /
    /// "Everything" ships <c>mt_c0201a0153_wrs_a.mtrl</c> (moved to character.shpk by the gear shader upgrade, index/mask
    /// form, no mask) with its <c>_n</c>/<c>_id</c>/<c>_m</c>, the still-legacy <c>mt_c0101a0153_wrs_a.mtrl</c> and
    /// <c>mt_c0201a0153_wrs_b.mtrl</c> (characterglass.shpk); the c0201 model comes from the Single group "Body Shape"
    /// (Bibo+ / Rue+). Tests copy it to a temp folder and never write the original.</summary>
    internal const string EnaretosMod = Mods + ":charmed - by solona";

    /// <summary><c>PROTEUS_FLOW_HAIR</c>: one worn hair model (<c>c0201h0119_hir.mdl</c>, named as the game names it), read by
    /// the on-demand pack that compares it with and without hair directions in game (plan hair-flow-brush).</summary>
    internal const string FlowHair = "PROTEUS_FLOW_HAIR";

    /// <summary><c>PROTEUS_FLOW_MATERIAL</c>: that hair's own <c>hair.shpk</c> material. The pack draws every part with a
    /// darkened copy of it: on white hair in the sun the highlight cannot be seen, whatever the directions say.</summary>
    internal const string FlowMaterial = "PROTEUS_FLOW_MATERIAL";

    /// <summary>
    /// The uv transfer maps, which live in the repository (<c>Proteus/uvmaps</c>) but through Git LFS, so a checkout
    /// may hold only their pointers. Not a variable: found by walking up from the test binaries. <see cref="Path"/> gives
    /// the folder to hand <c>UVRemapService</c> as its plugin folder.
    /// </summary>
    internal const string UvMaps = "<uv transfer maps>";

    /// <summary>The bibo↔TBSE maps, likewise in the repository through Git LFS; <see cref="Path"/> gives the plugin folder.</summary>
    internal const string TbseUvMaps = "<bibo-tbse transfer maps>";

    /// <summary>The plugin folder whose <c>uvmaps</c> hold a real <paramref name="map"/>, or null.</summary>
    private static string? UvMapsFolder(string map = "gen3_to_bibo_transfer.tif")
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = System.IO.Path.Combine(dir.FullName, "Proteus", "uvmaps", map);
            if (File.Exists(path)) return IsTiff(path) ? System.IO.Path.Combine(dir.FullName, "Proteus") : null;
        }
        return null;
    }

    /// <summary>Whether a file opens as a TIFF; an LFS pointer begins "version https://…".</summary>
    private static bool IsTiff(string path) => Proteus.Services.UvMapFiles.IsMap(path);

    /// <summary>
    /// The one entry of a .pmp whose path ends in <paramref name="suffix"/>. By ending, so folder names a pack spells in
    /// characters a zip may encode either way (Shift's "•") do not matter; throws unless exactly one entry matches.
    /// </summary>
    internal static byte[] PackEntryEndingWith(string packNeed, string suffix)
    {
        using var zip = ZipFile.OpenRead(Path(packNeed));
        var matches = zip.Entries.Where(e => e.FullName.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                                 .ToList();
        if (matches.Count != 1)
            throw new InvalidDataException($"{matches.Count} entries of {Path(packNeed)} end in {suffix}, not one");
        using var s = matches[0].Open();
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>
    /// Where a need points. When its variable is not set the result is a relative path under a folder that does not
    /// exist, so nothing ever reads the wrong file — the attribute has skipped the test before it got here.
    /// </summary>
    internal static string Path(string need)
    {
        if (need == UvMaps) return UvMapsFolder() ?? "<uv transfer maps not here>";
        if (need == TbseUvMaps) return UvMapsFolder("bibo_to_tbse_transfer.tif") ?? "<bibo-tbse transfer maps not here>";
        int colon = need.IndexOf(':');
        string variable = colon < 0 ? need : need[..colon];
        string relative = colon < 0 ? "" : need[(colon + 1)..].Replace('/', System.IO.Path.DirectorySeparatorChar);
        string root = Environment.GetEnvironmentVariable(variable) is { Length: > 0 } set ? set : "<" + variable + " not set>";
        return relative.Length == 0 ? root : System.IO.Path.Combine(root, relative);
    }

    /// <summary>Why these needs cannot be met here, or null when all of them can.</summary>
    internal static string? Missing(IEnumerable<string> needs)
    {
        var missing = new List<string>();
        foreach (var need in needs)
        {
            if (need == UvMaps)
            {
                if (UvMapsFolder() == null) missing.Add("the uv transfer maps are not here (Git LFS not fetched)");
                continue;
            }
            if (need == TbseUvMaps)
            {
                if (UvMapsFolder("bibo_to_tbse_transfer.tif") == null)
                    missing.Add("the bibo-tbse transfer maps are not here (Git LFS not fetched)");
                continue;
            }
            int colon = need.IndexOf(':');
            string variable = colon < 0 ? need : need[..colon];
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
                missing.Add(variable + " is not set");
            else if (!File.Exists(Path(need)) && !Directory.Exists(Path(need)))
                missing.Add(Path(need) + " does not exist");
        }
        return missing.Count == 0 ? null : "needs local data: " + string.Join("; ", missing.Distinct());
    }

    /// <summary>One entry of a .pmp (a zip), by its path inside the pack.</summary>
    internal static byte[] PackEntry(string packNeed, string entry)
    {
        using var zip = ZipFile.OpenRead(Path(packNeed));
        var e = zip.GetEntry(entry) ?? throw new FileNotFoundException($"{entry} is not in {Path(packNeed)}");
        using var s = e.Open();
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
}

/// <summary>A <see cref="FactAttribute"/> that skips, saying why, unless every need is met (see <see cref="LocalData"/>).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LocalDataFactAttribute : FactAttribute
{
    public LocalDataFactAttribute(params string[] needs)
    {
        if (LocalData.Missing(needs) is { } why) Skip = why;
    }
}

/// <summary>A <see cref="TheoryAttribute"/> that skips, saying why, unless every need is met (see <see cref="LocalData"/>).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LocalDataTheoryAttribute : TheoryAttribute
{
    public LocalDataTheoryAttribute(params string[] needs)
    {
        if (LocalData.Missing(needs) is { } why) Skip = why;
    }
}
