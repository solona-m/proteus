using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;

namespace Proteus;

/// <summary>
/// Whether Proteus overlays a mod onto a vanilla (gen2) body, stored per mod; read only through
/// <see cref="Configuration.OverlaysVanillaFor"/>. Members kept with their values so older configs deserialize.
/// </summary>
public enum SiblingSynthesisMode
{
    /// <summary>No vanilla (gen2).</summary>
    Off = 0,
    /// <summary>LEGACY: now identical to <see cref="AllBodies"/>.</summary>
    BiboGen3Only = 1,
    /// <summary>Vanilla (gen2) is overlaid whenever the character is wearing it.</summary>
    AllBodies = 2,
}

/// <summary>
/// Legacy storage for <see cref="Configuration.HideConnectorMeshes"/>, kept with its member names only so older
/// configs still deserialize.
/// </summary>
public enum ConnectorMeshMode
{
    Off = 0,
    Neolithe = 1,
}

/// <summary>Cached classification of one mod directory for <see cref="Configuration.KnownBodyMods"/>.</summary>
[Serializable]
public class BodyModCacheEntry
{
    /// <summary>Ships files under a skin surface tree (body/face/hair/tail/zear); the wide verdict that drives cache invalidation.</summary>
    public bool IsBodyMod { get; set; }

    /// <summary>Provides at least one game path the composite reads as a base; the narrow verdict that gates a
    /// recomposite. Computed against <see cref="BaseKeysHash"/>.</summary>
    public bool AffectsComposite { get; set; }

    /// <summary>Content hash of the composite base set <see cref="AffectsComposite"/> was computed against; a
    /// mismatch retires that verdict, since our inputs moved while the mod did not.</summary>
    public int BaseKeysHash { get; set; }

    public long Fingerprint { get; set; }
}

/// <summary>
/// The plugin's settings. Threading rule: change a collection on it in place only on the framework thread, or on any
/// other thread inside <see cref="Gate"/>; a save serialises every collection, on the framework thread, inside the gate
/// (see <see cref="ConfigSaveScheduler"/>). Inside the gate: no I/O, no waiting, no IPC, no logging.
/// </summary>
[Serializable]
public class Configuration : IPluginConfiguration
{
    /// <summary>Held by a save while it serialises, and by a worker while it changes a collection in place.</summary>
    [JsonIgnore] internal object Gate { get; } = new();

    [NonSerialized] private ConfigSaveScheduler? saver;

    internal void AttachSaver(ConfigSaveScheduler scheduler) => saver = scheduler;

    /// <summary>At unload: write what is pending, then drop every later save (a dev reload must not be overwritten).</summary>
    internal void FlushAndCloseSaves() => saver?.FlushAndClose();

    /// <summary>
    /// Current config schema version. Bump whenever a STORED value has to be reinterpreted on load, and add the step
    /// to <see cref="Migrate"/>. A new config is stamped current, so it never runs old migrations.
    /// </summary>
    public const int CurrentVersion = 9;

    public int Version { get; set; } = CurrentVersion;

    public bool PluginEnabled { get; set; } = true;

    /// <summary>
    /// How many times the "you are on the old plugin repo URL" notice has been shown; persisted so the cap
    /// (Plugin.MirrorNoticeLimit) holds across restarts.
    /// </summary>
    public int MirrorNoticeShown { get; set; }

    /// <summary>
    /// The highest <see cref="Plugin.CurrentWhatsNew"/> generation whose release notes have been read. Zero on a
    /// fresh config AND on one written before this field existed, so a new install and an upgrade both see the
    /// current notes exactly once. Written when the window is CLOSED, so a crash cannot burn the one showing.
    /// </summary>
    public int WhatsNewShown { get; set; }

    /// <summary>
    /// Whether release notes of the given generation are still owed to this install. The one place the gate is
    /// decided, so the window, the plugin and the tests cannot drift apart on what "already read" means.
    /// </summary>
    public bool WantsWhatsNew(int generation) => WhatsNewShown < generation;

    /// <summary>
    /// Let Proteus act on its own initiative: ambient events recomposite and reload the character. Off makes it
    /// reactive: editor actions still recomposite, but nothing reloads until something redraws the character. On by default.
    /// </summary>
    public bool AutoRedraw { get; set; } = true;

    /// <summary>
    /// Legacy inverted form of <see cref="AutoRedraw"/>, read ONCE by the v3 -> v4 migration; deleting it would reset
    /// everyone's old choice.
    /// </summary>
    public bool DisableAutoRedraw { get; set; } = false;

    /// <summary>
    /// Block-compress the baked output textures (about 4x smaller on disk and in VRAM). BC7 for skin channels (the normal
    /// carries B/A data); the index texture is never compressed. Off by default: uncompressed B8G8R8A8.
    /// </summary>
    public bool EnableCompression { get; set; } = false;

    /// <summary>
    /// Render shell coverage as a hard alpha-test cutout instead of smooth alpha blending, so sphere maps and metalness
    /// survive gpose's transparent pass. Off by default: sheer fabrics need smooth edges. Experimental.
    /// </summary>
    public bool GearCutoutAlpha { get; set; } = false;

    /// <summary>
    /// Prefer Glamourer's in-place reload over a full Penumbra redraw, avoiding the respawn flicker. On by default;
    /// falls back to a redraw when Glamourer cannot.
    /// </summary>
    public bool UseInPlaceReload { get; set; } = true;

    /// <summary>
    /// The folder the Import tab's file picker opens in, persisted because packs usually come from one download folder.
    /// </summary>
    public string LastImportDir { get; set; } = string.Empty;

    public int ManagedModPriority { get; set; } = 900;

    /// <summary>
    /// Let Proteus raise the managed mod's priority above any mod confirmed to win a path it publishes. On by default,
    /// because that loss is otherwise invisible (overlays half-apply); acts only on a confirmed loss (VerifyRedirectsLive).
    /// </summary>
    public bool AutoRaiseModPriority { get; set; } = true;

    /// <summary>
    /// How strongly to suppress skin-tone tinting on opaque overlay pixels (0–1), by fading the normal's
    /// skin-color-influence channel. 1 (default) keeps authored colour; 0 disables it.
    /// </summary>
    public float SkinColorSuppression { get; set; } = 1f;

    /// <summary>
    /// Strength of the ambient-occlusion contact shadow baked onto the skin just outside garment edges (0–2); 0 = off.
    /// </summary>
    public float AmbientOcclusionStrength { get; set; } = 1f;

    /// <summary>
    /// How far the AO shadow spreads, as a fraction of the skin texture width (UI range 0.001–0.005). Shared by the
    /// shadow and the normal indent.
    /// </summary>
    public float AmbientOcclusionSoftness { get; set; } = 0.003f;

    /// <summary>
    /// Depth of the normal-map indentation ("Skindenting") baked at garment edges (0–10); 0 = off. Uses the AO
    /// silhouette and softness.
    /// </summary>
    public float AmbientOcclusionNormalDepth { get; set; } = 7f;

    /// <summary>
    /// Skip skin the second-skin shell would otherwise draw twice, which doubles the alpha on a semi-transparent shell.
    /// On by default and body-agnostic; see <c>SecondSkinWriter.PlanConnectorDrops</c>.
    /// </summary>
    public bool HideRedundantMeshes { get; set; } = true;

    /// <summary>
    /// Legacy storage for the body-specific form of <see cref="HideRedundantMeshes"/>. Never read; kept so the name
    /// is not reused for something else.
    /// </summary>
    public ConnectorMeshMode HideConnectorMeshes { get; set; } = ConnectorMeshMode.Off;

    /// <summary>
    /// Master switch for light-sensitive glow. Off stops the light probe and every row glows at its authored brightness.
    /// </summary>
    public bool LightResponseEnabled { get; set; } = true;

    /// <summary>
    /// Pin the light level by hand instead of reading the scene: for testing dark-only glow and for gpose.
    /// </summary>
    public bool LightResponseManual { get; set; }

    /// <summary>The pinned level (0 = pitch dark, 1 = full daylight) used while
    /// <see cref="LightResponseManual"/> is on.</summary>
    public float LightResponseManualLevel { get; set; } = 0f;

    /// <summary>When true, saving a Glamourer design auto-captures the current Proteus state bound to it.</summary>
    public bool DesignBindingEnabled { get; set; } = true;

    /// <summary>
    /// When true, putting on a bound gear piece applies the Proteus mods saved with it, and taking it off switches them off
    /// or puts back one already on (<c>GearBindingService</c>). Off by default; a new field, so older configs load it off with no migration.
    /// Independent of <see cref="DesignBindingEnabled"/>; a bound design always wins.
    /// </summary>
    public bool GearBindingEnabled { get; set; } = false;

    /// <summary>
    /// Also treat Glamourer's automation applies (gearset / job change) as design applications, inferred as in
    /// <c>DesignBindingService.IsInferredAutomationApply</c>. Restore-only. Requires <see cref="DesignBindingEnabled"/>.
    /// </summary>
    public bool DesignBindingFollowsAutomation { get; set; } = true;

    /// <summary>
    /// When a bound design is applied, unequip slots it leaves unset and switch off imported packs its binding didn't
    /// capture. Explicit applies only. Off by default. Requires <see cref="DesignBindingEnabled"/>.
    /// </summary>
    public bool DesignBindingUnequipUnsetSlots { get; set; } = false;

    /// <summary>
    /// When a bound design is restored, also restore every mod on the character it captured (non-Proteus mods held
    /// with locked temporary settings). Off by default: Proteus mods only. Requires <see cref="DesignBindingEnabled"/>.
    /// </summary>
    public bool DesignBindingRestoresCharacterMods { get; set; } = false;

    /// <summary>
    /// With no real glasses worn, have Glamourer equip an invisible glasses item for the second-skin shell to ride.
    /// On by default; it writes a hidden bonus item to the player's Glamourer state, removed when no longer needed.
    /// </summary>
    public bool AutoInvisibleGlasses { get; set; } = true;

    /// <summary>
    /// Patch the worn hairstyle for hat compatibility (<c>atr_kam</c> above the hat line, a <c>shp_hib</c> press below).
    /// On by default (v8). It writes into another author's mod folder, so it acts only while a hat is worn, and the
    /// chat notice fires per hairstyle fitted.
    /// </summary>
    public bool AutoHatCompat { get; set; } = true;

    /// <summary>
    /// Draw worn gear whose mod still uses the pre-Dawntrail <c>characterlegacy.shpk</c> with Dawntrail's
    /// <c>character.shpk</c> instead (<c>ShaderUpgradeWatcher</c>), as it is put on, by rewriting the worn mod's own
    /// material files (each backed up first; "Undo for what I'm wearing" puts them back). Turning this off only stops
    /// further upgrades. Off by default, since it changes other authors' mods; a missing property reads off, so no
    /// migration.
    /// </summary>
    public bool AutoUpgradeLegacyShaders { get; set; } = false;

    /// <summary>
    /// "Gear variants": a worn piece whose mod ships one variant's material folder, worn in a variant that uses another,
    /// has every such variant pointed at the mod's folder by IMC entries written into the mod's default data
    /// (<c>VariantRepointWatcher</c>; recorded, "Undo for what I'm wearing" takes them out) — TexTools' "Apply to All
    /// Variants". Turning this off only stops further writes. On by default (the owner's call): a missing property reads
    /// on, so existing users get it too, with no migration.
    /// </summary>
    public bool AutoRepointVariants { get; set; } = true;

    /// <summary>
    /// "Old Bibo skin": a worn women's piece whose skin is named <c>_b</c> but drawn in the Bibo layout (original Bibo's
    /// name, which Bibo+ serves with gen3 textures) has that name changed to <c>_bibo</c> in its model file, once the
    /// geometry and the served checks pass (<c>OldBiboSkinStage</c>; backed up, "Undo for what I'm wearing" puts it back).
    /// Turning this off only stops further renames. On by default: a missing property reads on, with no migration.
    /// </summary>
    public bool AutoOldBiboSkin { get; set; } = true;

    /// <summary>
    /// A worn chest piece whose mod hides necklaces or bracelets only because the game's own table does has that corrected in
    /// its mod (<c>ShowAccessoriesStage</c>; recorded, "Undo for what I'm wearing" puts it back). Off only stops further edits.
    /// On by default, for existing users too: a config without it reads as on.
    /// </summary>
    public bool AutoShowAccessories { get; set; } = true;

    /// <summary>
    /// When the worn hairstyle is drawn as the game's own because its mod was made for another race only, port that
    /// race's model to the wearer's and publish it from the same option of the same mod (<c>HairPortWatcher</c>) — and
    /// do the same before it is worn for the player's hair mods (<c>HairPortScan</c>). On by default; a missing property
    /// keeps it, so no migration. The chat notice fires per equip port, and once per check.
    /// </summary>
    public bool AutoHairPort { get; set; } = true;

    /// <summary>
    /// Whether a check of every hair mod in the player's collection (<c>HairPortScan</c>) has run to the end once. Until
    /// it has, the first load with <see cref="AutoHairPort"/> on runs one; after that only switching the setting on,
    /// "Check now", and a mod installed, switched on or changed start a check. False when missing, so an update runs it.
    /// </summary>
    public bool HairPortFullScanDone { get; set; }

    /// <summary>
    /// When a Miqo'te wears a hair mod whose hairstyle has cat ears, point the mod's redirect at an earless copy of it
    /// (<c>HairPortWatcher</c>, <c>EarlessHairWriter</c>); turning it off points every one back. Off by default; a
    /// missing property reads off, so no migration. Works with <see cref="AutoHairPort"/> on or off.
    /// </summary>
    public bool EarlessMiqoteHair { get; set; }

    /// <summary>
    /// <see cref="EarlessMiqoteHair"/> was turned off and the pass putting the ears back on every mod has not finished
    /// yet: kept across a restart, so a pass Penumbra was not there for, or that was busy, still runs.
    /// </summary>
    public bool EarlessRestorePending { get; set; }

    /// <summary>
    /// Fit a hairstyle whose author already gave it hat support too, discarding theirs (<c>shp_hib</c> and
    /// <c>atr_kam</c>) for Proteus's own. Off by default: an author's hand-made press is usually the better one.
    /// Switching it off in Settings > Hair puts the author's version back, from the backup, on every hairstyle it
    /// replaced in every mod (<c>HatCompatWatcher.RestoreReplaced</c>).
    /// </summary>
    public bool ReplaceAuthoredHatCompat { get; set; }

    /// <summary>
    /// Render asymmetric FACE art by rewriting the face model into the doubled sheet layout. On by default: a shell
    /// cannot carry a face (it has no shape keys, so it cannot blink). Off falls back to the fold.
    /// </summary>
    public bool FaceUvInPlace { get; set; } = true;

    /// <summary>
    /// Stop the window's decorative motion: hovers land at once, the ambient glow and pulses hold still. For people
    /// who find motion distracting or uncomfortable.
    /// </summary>
    public bool ReduceMotion { get; set; } = false;

    /// <summary>Paint the slow ember glow behind the status window's contents.</summary>
    public bool AmbientBackground { get; set; } = true;

    // No "hat-compat notice shown" flag: the notice fires per hairstyle fitted, tracked by the patch record on disk.

    /// <summary>
    /// Which accessory slots hold an invisible "Emperor's New" piece that PROTEUS equipped: a comma-joined set of
    /// "rir", "ril", "wrs", "nek", "ear", or null. The name is stale but renaming would lose this ownership record, which is
    /// the only thing separating our piece from one the player wears by choice.
    /// </summary>
    public string? InjectedRingSlot { get; set; }

    /// <summary>
    /// Whether the invisible glasses on the player's face are a pair PROTEUS equipped. The carrier is a real item
    /// (<see cref="Services.InvisibleGlasses"/>) that players can also wear by choice, so this record, not the item, is what makes it ours to remove.
    /// </summary>
    public bool InjectedGlasses { get; set; }

    /// <summary>
    /// The body mod the Studio's Body size tool last refitted ONTO, for any garment part, by folder. Null until one is
    /// chosen. What a garment opens on when its own part has none remembered (<see cref="RetargetBodyByPart"/>) and no
    /// body is chosen yet.
    /// <para/>
    /// A player refits onto the body they are wearing, over and over, across every garment they own — so the last
    /// answer is very nearly always the next one. Only the destination is remembered: the "made for" side belongs to
    /// the garment, and the detector reads it off the model.
    /// </summary>
    public string? RetargetBodyDir { get; set; }

    /// <summary>
    /// The body mod the Body size tool last refitted onto for each garment part ("_top", "_dwn", "_glv", "_sho"), by
    /// folder: a player wearing the chest from one body mod and the legs from another opens tops and bottoms each on
    /// its own. Read only through <see cref="Services.RememberedTargets"/>.
    /// </summary>
    public Dictionary<string, string> RetargetBodyByPart { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Per body mod folder, per body slot ("_top", "_dwn", …), the size last refitted onto in that mod, by the option's
    /// file relative to it — the same identity the panel pairs and de-duplicates by, and the only one that survives an
    /// author reusing a name (Neolithe has eight options called "SFW M"). Kept per mod, so picking another one forgets
    /// nothing. Read only through <see cref="Services.RememberedTargets"/>, which matches folders without regard to case.
    /// </summary>
    public Dictionary<string, Dictionary<string, string>> RetargetSizesByBody { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Before v9: the sizes for <see cref="RetargetBodyDir"/> alone. Kept so an older config can still be read; the v9
    /// step moves them into <see cref="RetargetSizesByBody"/> and empties this.
    /// </summary>
    public Dictionary<string, string> RetargetTargets { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The highest <see cref="Gui.BodyRetargetPanel.GuideVersion"/> of the Body size tips that has been dismissed. They
    /// open the first time the tool is chosen and again whenever the tips change; it is the CLOSE that records it, as
    /// with <see cref="WhatsNewShown"/>, so a crash with them on screen leaves them still owed. Replaces a yes/no
    /// flag of testing-537, which is ignored on load, so anyone who dismissed those five tips sees all six.
    /// </summary>
    public int RetargetGuideSeen { get; set; }

    /// <summary>
    /// The bodies last ticked in the Body size tool's "every size for other bodies" (keys of
    /// <see cref="Services.SupportedBodies.Choices"/>, or <c>mod:women:&lt;folder&gt;</c> / <c>mod:men:&lt;folder&gt;</c> for an
    /// installed body mod without a size list of its own), so an author adding sizes to one mod after another ticks them
    /// once. A tick for a body not installed now is kept, and counts again once it is.
    /// </summary>
    public List<string> SizeSetBodies { get; set; } = [];

    /// <summary>With <see cref="SizeSetBodies"/>, refit onto each body's Yet Another Skeleton sizes where it has them.
    /// On by default: the mod packer's default too.</summary>
    public bool SizeSetYas { get; set; } = true;

    /// <summary>With <see cref="SizeSetBodies"/>, make sizes of a mod's shoes and gloves too, their own feet and hands
    /// kept. On by default; a config saved before it existed has no such key and keeps this default (no migration).</summary>
    public bool SizeSetEnds { get; set; } = true;

    /// <summary>The Studio's brush and move tools hold the character still while they work on it (the snowflake toggle).
    /// On by default; a config saved before it existed has no such key and keeps this default (no migration).</summary>
    public bool StudioFreezeCharacter { get; set; } = true;

    /// <summary>A model picked in the Studio's list is put on the character (<see cref="Services.StudioWear"/>). On by
    /// default; a config saved before it existed has no such key and keeps this default (no migration).</summary>
    public bool StudioWearPicks { get; set; } = true;

    /// <summary>With <see cref="SizeSetBodies"/>, bring each new body's piercings in with its skin. Off by default; a
    /// config saved before it existed has no such key and reads false (no migration). Nails come in either way.</summary>
    public bool SizeSetPiercings { get; set; }

    /// <summary>With <see cref="SizeSetBodies"/>, bring each new body's pubes (any body material named "pube") in with its
    /// skin, where the piece shows that skin and no cloth covers it. Off by default; a config saved before it existed has
    /// no such key and reads false (no migration).</summary>
    public bool SizeSetPubes { get; set; }

    /// <summary>With <see cref="SizeSetBodies"/>, keep each new body's skin whole on chest and legs sizes, rather than
    /// leaving it out where the author deleted theirs. Off by default; a config saved before it existed has no such key
    /// and reads false (no migration). Shoes and gloves are cut either way.</summary>
    public bool SizeSetKeepHiddenSkin { get; set; }

    /// <summary>
    /// Refit chest, legs, hands and feet gear onto the collection's preferred body as it is equipped — see
    /// <see cref="Services.AutoRefitWatcher"/>. Off by default: it writes into the gear's own mod.
    /// </summary>
    public bool AutoRefitEnabled { get; set; }

    /// <summary>
    /// With <see cref="AutoRefitEnabled"/>, refit the game's own gear too, into a mod of Proteus's own per item. A
    /// separate switch because every unmodded piece put on makes a new mod.
    /// </summary>
    public bool AutoRefitVanilla { get; set; }

    /// <summary>
    /// With <see cref="AutoRefitEnabled"/>, bring the new body's piercings in with its skin. Off by default; a config
    /// saved before it existed has no such key and reads false (no migration). Nails come in either way, and refits
    /// already made keep what they were made with.
    /// </summary>
    public bool AutoRefitPiercings { get; set; }

    /// <summary>
    /// With <see cref="AutoRefitEnabled"/>, bring the new body's pubes (any body material named "pube") in with its skin.
    /// Off by default; a config saved before it existed has no such key and reads false (no migration). Refits already
    /// made keep what they were made with.
    /// </summary>
    public bool AutoRefitPubes { get; set; }

    /// <summary>
    /// The body and sizes gear is refitted onto, per Penumbra collection, keyed by the collection's id
    /// (<c>Guid.ToString("D")</c>) — a collection is a character's look, and two characters can wear different bodies.
    /// A collection with no entry is left alone. OrdinalIgnoreCase, which survives deserialization (populated in place).
    /// </summary>
    public Dictionary<string, AutoRefitPreference> AutoRefitByCollection { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The Glamourer design whose binding was active when the plugin last ran, so a reload can pick it back up
    /// (Glamourer signals nothing for an already-applied design). Null = nothing active. Restored only after
    /// <c>DesignBindingService.TryBootRestore</c> verifies it.
    /// </summary>
    public Guid? LastActiveDesignId { get; set; } = null;

    /// <summary>Optional explicit path to Glamourer's designs directory; null = derive from the config dir.</summary>
    public string? GlamourerDesignDirOverride { get; set; } = null;

    /// <summary>
    /// The user has dragged the status window to a size of their own. Until they do, it fits itself to each
    /// tab's controls when the tab changes; from then on it keeps <see cref="TogglesWindowWidth"/> ×
    /// <see cref="TogglesWindowHeight"/>.
    /// </summary>
    public bool WindowUserSized { get; set; } = false;

    /// <summary>
    /// Size the user dragged the status window to, used on every tab once <see cref="WindowUserSized"/> is set.
    /// UNSCALED: Dalamud's window host applies the UI scale, so a scaled value would compound on restore.
    /// </summary>
    public float TogglesWindowWidth { get; set; } = 900f;

    /// <inheritdoc cref="TogglesWindowWidth"/>
    public float TogglesWindowHeight { get; set; } = 700f;

    /// <summary>
    /// Directory the last <c>.pmp</c> export was saved to; null or missing falls back to the desktop.
    /// </summary>
    public string? LastExportDirectory { get; set; } = null;

    /// <summary>Per-mod sibling-synthesis mode, keyed by Penumbra mod directory. Absent = vanilla on; only
    /// <see cref="SiblingSynthesisMode.Off"/> is ever written now (see <see cref="OverlaysVanillaFor"/>).</summary>
    public Dictionary<string, SiblingSynthesisMode> SiblingSynthesis { get; set; } = new();

    /// <summary>
    /// Ceiling on decoded-texture memory, in MB (a 4K RGBA texture is 64 MB). Pays off only above the composite's whole
    /// working set; the default is sized to the machine (<see cref="DefaultDecodeCacheBudgetMb"/>).
    /// </summary>
    public int DecodeCacheBudgetMb { get; set; } = DefaultDecodeCacheBudgetMb();

    /// <summary>Hard bounds on the budget, shared by the settings slider and the migration.</summary>
    public const int MinDecodeCacheBudgetMb = 512;
    public const int MaxDecodeCacheBudgetMb = 32768;

    /// <summary>
    /// A budget sized to the machine: an eighth of physical RAM, clamped to [2 GB, 16 GB]; 2048 when RAM reads 0.
    /// </summary>
    public static int DefaultDecodeCacheBudgetMb()
    {
        long ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (ram <= 0) return 2048;
        return (int)Math.Clamp(ram / 8 / (1024 * 1024), 2048, 16384);
    }

    /// <summary>LEGACY, read-only: mods the user switched AO off for under the old opt-out rule; still honoured by
    /// <see cref="AmbientOcclusionEnabledFor"/>. OrdinalIgnoreCase, which survives deserialization (populated in place).</summary>
    public HashSet<string> AmbientOcclusionDisabledMods { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Explicit per-mod AO/Skindenting choices made by the USER, keyed by mod directory. Absent means the
    /// pack's own declaration decides; present wins over the pack.</summary>
    public Dictionary<string, bool> AmbientOcclusionOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether AO / Skindenting applies to a mod: the user's choice, then the legacy opt-out, then the pack's
    /// declaration, else OFF (it damages flat artwork; see <see cref="ProteusMetadata.AmbientOcclusion"/>).
    /// </summary>
    public bool AmbientOcclusionEnabledFor(string modDir, bool? packDeclared)
        => AmbientOcclusionOverrides.TryGetValue(modDir, out var user) ? user
         : !AmbientOcclusionDisabledMods.Contains(modDir) && (packDeclared ?? false);

    /// <summary>
    /// Whether a mod's overlays are baked onto a vanilla (gen2) body the character is wearing: on unless switched off
    /// for this mod. Permission, not detection: a body is baked only when its material is loaded.
    /// </summary>
    public bool OverlaysVanillaFor(string modDir) =>
        !SiblingSynthesis.TryGetValue(modDir, out var m) || m != SiblingSynthesisMode.Off;

    /// <summary>Mods the user switched "Overlay on men" OFF for, keyed by mod directory. Empty by default, so every mod is
    /// on and a config from before the switch reads as all on — no migration. OrdinalIgnoreCase, which survives
    /// deserialization (populated in place, like <see cref="AmbientOcclusionDisabledMods"/>).</summary>
    public HashSet<string> MenOverlayOffMods { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a mod's women's art is painted on a man (in his own layout, through the men's body maps): on unless
    /// switched off for this mod. Art made for men is never affected.
    /// </summary>
    public bool OverlaysMenFor(string modDir) => !MenOverlayOffMods.Contains(modDir);

    /// <summary>Per-mod cache of whether it ships body material redirects, keyed by mod directory. Invalidated by
    /// Fingerprint (size + mtime of the mod's manifests); spares the compositor a resource-tree walk.</summary>
    public Dictionary<string, BodyModCacheEntry> KnownBodyMods { get; set; } = new();

    /// <summary>Last-known active player material paths, persisted so boot does not need a resource-tree walk.</summary>
    public List<string>? CachedActiveMaterialPaths { get; set; } = null;

    /// <summary>Game paths the last composite read as bases, persisted so the "does this mod feed our composite?"
    /// test works from the first mod-settings event of a session.</summary>
    public List<string>? CachedCompositeBaseKeys { get; set; } = null;

    /// <summary>Shape of the composite the set above describes (a hash of its material paths), persisted with it.</summary>
    public int CachedCompositeBaseSignature { get; set; }

    /// <summary>Game model paths the second skin last APPENDED into (the player's own necklace/ring). Persisted
    /// because the managed mod masks these paths from a session's first composite. Carrier hosts are deliberately
    /// absent: their model is replaced, never read.</summary>
    public List<string>? AppendHostModelPaths { get; set; } = null;

    /// <summary>User-chosen stacking order for overlays within one Penumbra multi-select group, keyed by
    /// <see cref="StackKey"/> → option names TOP-FIRST. Unlisted options fall after listed ones.</summary>
    public Dictionary<string, List<string>> OverlayStackOrder { get; set; } = new();

    /// <summary>Composite key for <see cref="OverlayStackOrder"/> (tuple keys don't round-trip through the config
    /// JSON). NUL-separated so neither part can collide.</summary>
    public static string StackKey(string modDir, string group) => modDir + "\u0000" + group;

    /// <summary>Position of <paramref name="option"/> in its group's user stack order (0 = top), or
    /// <see cref="int.MaxValue"/> when unset, so an all-unset group stays a tie.</summary>
    public int StackIndexOf(string modDir, string group, string option)
    {
        if (OverlayStackOrder.TryGetValue(StackKey(modDir, group), out var order))
        {
            int i = order.FindIndex(o => string.Equals(o, option, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return i;
        }
        return int.MaxValue;
    }

    /// <summary>Persist the full top-first order for a group and save.</summary>
    public void SetStackOrder(string modDir, string group, IEnumerable<string> optionsTopFirst)
    {
        OverlayStackOrder[StackKey(modDir, group)] = new List<string>(optionsTopFirst);
        Save();
    }

    /// <summary>
    /// One flat top-first stack of <see cref="ModStackEntry"/> values per MOD, spanning every group; what the tab strip
    /// writes. <see cref="OverlayStackOrder"/> is still honoured as a lower-priority tiebreak.
    /// </summary>
    public Dictionary<string, List<string>> OverlayModStackOrder { get; set; } = new();

    /// <summary>Identifies one option inside a mod-wide stack. NUL-separated, same reasoning as StackKey.</summary>
    public static string ModStackEntry(string group, string option) => group + "\u0000" + option;

    /// <summary>Position of (group,option) in a top-first <see cref="ModStackEntry"/> list (0 = top), or
    /// <see cref="int.MaxValue"/> when not listed. Shared by the composite sort and the tab strip.</summary>
    public static int ModStackIndexIn(IReadOnlyList<string> order, string group, string option)
    {
        var key = ModStackEntry(group, option);
        for (int i = 0; i < order.Count; i++)
            if (string.Equals(order[i], key, StringComparison.OrdinalIgnoreCase))
                return i;
        return int.MaxValue;
    }

    /// <summary>Position in the mod-wide stack (0 = top), or <see cref="int.MaxValue"/> when unset.</summary>
    public int ModStackIndexOf(string modDir, string group, string option)
        => OverlayModStackOrder.TryGetValue(modDir, out var order)
            ? ModStackIndexIn(order, group, option)
            : int.MaxValue;

    /// <summary>Persist the mod's full top-first stack across all groups, and save.</summary>
    public void SetModStackOrder(string modDir, IEnumerable<(string Group, string Option)> topFirst)
    {
        OverlayModStackOrder[modDir] = topFirst.Select(x => ModStackEntry(x.Group, x.Option)).ToList();
        Save();
    }

    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        Migrate();
        pluginInterface.SavePluginConfig(this);
    }

    /// <summary>
    /// Carry a config written by an older build forward. Runs once at load, and <see cref="Initialize"/> saves the result.
    /// </summary>
    internal void Migrate()
    {
        // v1 -> v2: block compression forced off for existing configs.
        if (Version < 2) EnableCompression = false;

        // v2 -> v3: machine-sized decode-cache budget, only where the value is still the old default.
        if (Version < 3 && DecodeCacheBudgetMb == 2048)
            DecodeCacheBudgetMb = DefaultDecodeCacheBudgetMb();

        // v3 -> v4: carry the inverted "Disable auto redraw" choice into AutoRedraw.
        if (Version < 4) AutoRedraw = !DisableAutoRedraw;

        // v5 -> v6: hat compatibility off for everyone (undoing v4 -> v5's unconditional on).
        if (Version < 6) AutoHatCompat = false;

        // v6 -> v7: redundant-mesh hiding on for everyone, ignoring the old connector-mesh enum.
        if (Version < 7) HideRedundantMeshes = true;

        // v7 -> v8: hat compatibility on for everyone, once; a later opt-out sticks.
        if (Version < 8) AutoHatCompat = true;

        // v8 -> v9: the Body size tool's memory kept per part and per body.
        if (Version < 9) Services.RememberedTargets.MigrateToPerBody(this);

        Version = CurrentVersion;
    }

    /// <summary>
    /// Write the settings: now on the framework thread, else on its next tick. Never throws once the plugin has
    /// attached its <see cref="ConfigSaveScheduler"/>; the caller is named in the log.
    /// </summary>
    public void Save([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        if (saver != null) saver.Save($"{Path.GetFileName(file)}:{line}");
        else Plugin.PluginInterface.SavePluginConfig(this);
    }
}

/// <summary>One collection's preferred body for the automatic refit (<see cref="Configuration.AutoRefitByCollection"/>).</summary>
[Serializable]
public class AutoRefitPreference
{
    /// <summary>The collection's name when the preference was set — shown when the collection itself is gone.</summary>
    public string CollectionName { get; set; } = "";

    /// <summary>
    /// The one body mod every part was refitted onto, by folder, before each part had its own — and what an older build
    /// still reads. Applies to every part while none of <see cref="ChestBody"/>, <see cref="LegsBody"/>,
    /// <see cref="HandsBody"/> and <see cref="FeetBody"/> is set; kept as the chest's body (else the first part set)
    /// once they are. Read only through <see cref="BodyOf"/> and <see cref="HasAnyBody"/>: renamed from <c>BodyDir</c>,
    /// its key in the file, so no reader of the old meaning compiles.
    /// </summary>
    [JsonProperty("BodyDir")]
    public string LegacyBodyDir { get; set; } = "";

    /// <summary>The body mod each part is refitted onto, by folder; empty for none (see <see cref="BodyOf"/>).</summary>
    public string ChestBody { get; set; } = "";

    /// <inheritdoc cref="ChestBody"/>
    public string LegsBody { get; set; } = "";

    /// <inheritdoc cref="ChestBody"/>
    public string HandsBody { get; set; } = "";

    /// <inheritdoc cref="ChestBody"/>
    public string FeetBody { get; set; } = "";

    /// <summary>The chest size refitted onto.</summary>
    public BodySizeRef? Chest { get; set; }

    /// <summary>The legs size refitted onto.</summary>
    public BodySizeRef? Legs { get; set; }

    /// <summary>The hands size refitted onto; null follows the chest or legs size (see
    /// <c>AutoRefitTargets.Matched</c>).</summary>
    public BodySizeRef? Hands { get; set; }

    /// <summary>The feet size refitted onto; null follows the chest or legs size.</summary>
    public BodySizeRef? Feet { get; set; }

    /// <summary>
    /// Parts whose size waits to be filled from what the character wears in their body (see
    /// <c>AutoRefitDecisions.ApplySnapshot</c>), by slot: true where the body's first size stands in when nothing worn
    /// can be read — the first body picked — false where the size is then left unchosen. Filled by the watcher on the
    /// framework thread, so it lands with Settings closed. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public Dictionary<string, bool> PendingFill { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Parts = ["_top", "_dwn", "_glv", "_sho"];

    /// <summary>Any part has a body of its own: the legacy body stops applying.</summary>
    private bool PerPart => ChestBody.Length > 0 || LegsBody.Length > 0 || HandsBody.Length > 0 || FeetBody.Length > 0;

    /// <summary>
    /// Parts set to None: gear worn in the slot is left as it is. Not the same as a part with no body chosen, which the
    /// first body picked fills. An older build ignores this and reads the part as having no body. Set through
    /// <see cref="SetNone"/>. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public HashSet<string> NotRefitted { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="slot"/> is set to None (see <see cref="NotRefitted"/>).</summary>
    public bool IsNone(string slot) => NotRefitted.Contains(slot);

    /// <summary>Set <paramref name="slot"/> to None: no body, no size, until a body is picked for it.</summary>
    public void SetNone(string slot)
    {
        if (!Parts.Contains(slot)) return;
        SetBody(slot, "");
        SetSize(slot, null);
        NotRefitted.Add(slot);
    }

    /// <summary>The body mod <paramref name="slot"/> is refitted onto; empty for none.</summary>
    public string BodyOf(string slot)
        => IsNone(slot) ? "" : !PerPart ? LegacyBodyDir : slot switch
        {
            "_top" => ChestBody,
            "_dwn" => LegsBody,
            "_glv" => HandsBody,
            "_sho" => FeetBody,
            _ => "",
        };

    /// <summary>Some part has a body to refit onto.</summary>
    public bool HasAnyBody() => Parts.Any(p => BodyOf(p).Length > 0);

    /// <summary>The size remembered for <paramref name="slot"/>; null for none, which for hands and feet is matched.</summary>
    public BodySizeRef? SizeOf(string slot) => slot switch
    {
        "_top" => Chest,
        "_dwn" => Legs,
        "_glv" => Hands,
        "_sho" => Feet,
        _ => null,
    };

    /// <summary>Remember <paramref name="size"/> for <paramref name="slot"/>. A size chosen ends any wait to fill it.</summary>
    public void SetSize(string slot, BodySizeRef? size)
    {
        switch (slot)
        {
            case "_top": Chest = size; break;
            case "_dwn": Legs = size; break;
            case "_glv": Hands = size; break;
            case "_sho": Feet = size; break;
            default: return;
        }
        PendingFill.Remove(slot);
    }

    /// <summary>
    /// Refit <paramref name="slot"/> onto body <paramref name="dir"/>. A preference from before each part had its own
    /// body has its one body copied to every part first, so the others keep it; <see cref="LegacyBodyDir"/> then follows
    /// the chest's body, else the first part's, for an older build. A body picked ends None.
    /// </summary>
    public void SetBody(string slot, string dir)
    {
        if (!PerPart && LegacyBodyDir.Length > 0)
            ChestBody = LegsBody = HandsBody = FeetBody = LegacyBodyDir;
        switch (slot)
        {
            case "_top": ChestBody = dir; break;
            case "_dwn": LegsBody = dir; break;
            case "_glv": HandsBody = dir; break;
            case "_sho": FeetBody = dir; break;
            default: return;
        }
        if (dir.Length > 0) NotRefitted.Remove(slot);
        // From the fields, not BodyOf: that falls back to the old legacy body once the last part has none.
        LegacyBodyDir = new[] { ChestBody, LegsBody, HandsBody, FeetBody }.FirstOrDefault(d => d.Length > 0) ?? "";
    }

    /// <summary>
    /// Every mod group (<c>"modDir|group"</c>) a refit has been switched on in, in this collection. Once there, a group
    /// that no longer holds a refit is the player's choice — "Original", or the author's own size — and putting the
    /// piece on again leaves it alone (see <c>AutoRefitDecisions.ChoseOtherwise</c>). OrdinalIgnoreCase, populated in place.
    /// </summary>
    public HashSet<string> SwitchedOn { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per mod group (<c>"modDir|group"</c>), the author's own size Proteus switched on there because it IS the size
    /// chosen. Ours, as a refit is: the player still wearing it has not chosen otherwise, and a later change of size may
    /// move them off it. Dropped again when a refit is switched on in its place. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public Dictionary<string, string> AuthorSwitchedOn { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per mod group (<c>"modDir|group"</c>), what the collection's OWN setting had ticked there before the refit first
    /// switched it — what undoing the automatic refit puts back. Recorded once, at the first switch, and never
    /// overwritten by a later one, which would record a refit as the "before". Missing for groups switched before it was
    /// kept. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public Dictionary<string, List<string>> Before { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The same, for a group a design held at the time (see <c>DesignBindingService.HeldSelection</c>): what the hold
    /// had ticked, put back into the hold on undo. Kept apart from <see cref="Before"/>, because the hold is the design's
    /// state and the collection's own setting the player's — restoring one into the other left a released design
    /// showing the design's size. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public Dictionary<string, List<string>> HeldBefore { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The mods (by folder) that had no setting of the collection's OWN before the refit first switched ANY group of
    /// them — inherited from another collection, or never set. Undoing the last switched group of such a mod hands it
    /// back to inheritance rather than writing <see cref="Before"/> into it, which would fix the inherited size in place
    /// and cut the mod off from the collection it inherits from.
    /// <para/>
    /// Per mod, not per group: the first group switched gives the mod a setting of its own, and the second group, read
    /// then, looked as if the player had made one — an outfit's top and legs refitted one after the other left the mod
    /// with its own setting for good. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public HashSet<string> InheritedBefore { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pieces whose automatic refit the player undid in this collection, by what the slot draws (<c>Worn.Key</c>,
    /// <c>"gamepath|moddir"</c>): put on again, they are left as they are. "Refit what I'm wearing now" refits one anyway
    /// and forgets it here. OrdinalIgnoreCase, populated in place.
    /// </summary>
    public HashSet<string> Declined { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every member, its collections copied: what an auto refit worker reads while the framework thread changes the
    /// live sets in place (see <see cref="Configuration"/>'s threading rule). <see cref="BodySizeRef"/> is replaced,
    /// never changed in place, so it is shared.
    /// </summary>
    internal AutoRefitPreference Copy() => new()
    {
        CollectionName   = CollectionName,
        LegacyBodyDir    = LegacyBodyDir,
        ChestBody        = ChestBody,
        LegsBody         = LegsBody,
        HandsBody        = HandsBody,
        FeetBody         = FeetBody,
        Chest            = Chest,
        Legs             = Legs,
        Hands            = Hands,
        Feet             = Feet,
        PendingFill      = new(PendingFill, StringComparer.OrdinalIgnoreCase),
        NotRefitted      = new(NotRefitted, StringComparer.OrdinalIgnoreCase),
        SwitchedOn       = new(SwitchedOn, StringComparer.OrdinalIgnoreCase),
        AuthorSwitchedOn = new(AuthorSwitchedOn, StringComparer.OrdinalIgnoreCase),
        Before           = CopyLists(Before),
        HeldBefore       = CopyLists(HeldBefore),
        InheritedBefore  = new(InheritedBefore, StringComparer.OrdinalIgnoreCase),
        Declined         = new(Declined, StringComparer.OrdinalIgnoreCase),
    };

    private static Dictionary<string, List<string>> CopyLists(Dictionary<string, List<string>> from)
    {
        var to = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in from) to[k] = [.. v];
        return to;
    }
}

/// <summary>
/// One body size, remembered so it can be found again at ANOTHER race than the one it was picked at: the settings list
/// the player's own race, while a refit may run at the race a garment is baked to, where the file differs but the
/// option is the same. The file is tried first, then the option by group, heading and name.
/// </summary>
[Serializable]
public class BodySizeRef
{
    public string Rel { get; set; } = "";
    public string Group { get; set; } = "";
    public string Section { get; set; } = "";
    public string Name { get; set; } = "";
}
