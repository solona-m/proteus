using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Converters;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>
/// The settings Copy Logs saves beside the log: everything on the Settings page, the bindings, every enabled mod's
/// Penumbra settings and every enabled Proteus mod's own. The file is posted publicly, so:
/// <list type="bullet">
/// <item>every string is written as it is, never as JSON text: an escaped name ("Y\u0027shtola") would get past
/// <see cref="LogAnonymizer"/>, which scrubs the finished text;</item>
/// <item>what a user typed to name a look (a design's or their own preset's name, a description) and a mod's author are left
/// out: people name those after characters the scrubber does not know. Ids stand in, and Proteus's log lines use the
/// same ids;</item>
/// <item>bindings and presets are printed field by field, never whole, so a field added later stays out until someone
/// adds it here. <see cref="Configuration"/> is the other way round: whole, but for <see cref="LeftOut"/>.</item>
/// </list>
/// Each section fails alone, and all of them share one time limit: this is pressed when things are broken.
/// </summary>
internal sealed class SettingsReport(
    Configuration config, CompositorService compositor, DesignBindingService designs, GearBindingService gear,
    PresetService presets, SidecarDiscoveryService discovery, PenumbraBridge penumbra, IFramework framework, IPluginLog log)
{
    /// <summary>How long the whole report may take.</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The most characters one section keeps.</summary>
    internal const int SectionMaxChars = 1_000_000;

    private const int OneLineMax = 160;

    /// <summary>The settings not printed: caches, folder paths, window and notice state, and fields no longer read.</summary>
    internal static readonly IReadOnlySet<string> LeftOut = new HashSet<string>(StringComparer.Ordinal)
    {
        // caches
        nameof(Configuration.KnownBodyMods), nameof(Configuration.CachedActiveMaterialPaths),
        nameof(Configuration.CachedCompositeBaseKeys), nameof(Configuration.CachedCompositeBaseSignature),
        nameof(Configuration.AppendHostModelPaths),
        // folders on the user's disk
        nameof(Configuration.LastImportDir), nameof(Configuration.LastExportDirectory), nameof(Configuration.GlamourerDesignDirOverride),
        // window and notice state
        nameof(Configuration.MirrorNoticeShown), nameof(Configuration.WhatsNewShown), nameof(Configuration.RetargetGuideSeen),
        nameof(Configuration.WindowUserSized), nameof(Configuration.TogglesWindowWidth), nameof(Configuration.TogglesWindowHeight),
        // kept only to read old configs
        nameof(Configuration.DisableAutoRedraw), nameof(Configuration.HideConnectorMeshes), nameof(Configuration.RetargetTargets),
    };

    // ── Live reads ──────────────────────────────────────────────────────────────

    /// <summary>The report's text. Never throws; a section that can't be read says so under its heading.</summary>
    public async Task<string> ReadAsync()
    {
        var times = new System.Collections.Concurrent.ConcurrentQueue<(string What, double Ms)>();
        // The live state is the framework thread's (bindings' bags are edited in place there), so each section is read and
        // written out in one call on it; each in a frame of its own, as all in one is a hitch the player sees.
        int turn = 0;
        Task<string> OnFramework(string what, Func<string> read) => framework.RunOnTick(() =>
        {
            var sw = Stopwatch.StartNew();
            try { return read(); }
            finally { times.Enqueue((what, sw.Elapsed.TotalMilliseconds)); }
        }, delayTicks: System.Threading.Interlocked.Increment(ref turn));

        var text = await BuildAsync(
        [
            ("Proteus", () => OnFramework("proteus", ReadConfig)),
            ("Design bindings", () => OnFramework("designs",
                () => DesignBindingsText(designs.Bindings, designs.ActiveDesignId, config))),
            ("Gear bindings", () => OnFramework("gear", () => GearBindingsText(gear.Bindings, gear.IsActive, config))),
            ("Enabled mods in Penumbra", () => OnFramework("penumbra", ReadPenumbra)),
            ("Enabled Proteus mods", () =>
            {
                var mods = discovery.DiscoverEnabled(out bool complete);   // disk reads, so on this worker
                return OnFramework("proteus mods", () => ProteusModsText(mods.Select(View).ToList(), complete));
            }),
        ], Limit).ConfigureAwait(false);

        log.Debug("[Proteus] Copy Logs: settings read, framework thread {0:F0} ms ({1})", times.Sum(t => t.Ms),
            string.Join(", ", times.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.What} {t.Ms:F0}"))));
        return text;
    }

    private string ReadConfig()
    {
        string json;
        lock (config.Gate) json = ConfigJsonText(config);
        return ConfigText(json) + Environment.NewLine
             + DiagnosticsText(compositor.BaseUpstreams(), compositor.ChannelContributions(),
                               config.EnableCompression && TextureLoader.CompressionRefused);
    }

    private string ReadPenumbra()
    {
        if (!penumbra.IsAvailable) return PenumbraText(null, null, null, null, _ => null, available: false);
        var id = penumbra.GetPlayerCollectionId();
        return id is not { } c
            ? PenumbraText(null, null, null, null, _ => null)
            : PenumbraText(c, penumbra.GetCollectionModSettings(c, ignoreTemporary: false),
                           penumbra.GetCollectionModSettings(c, ignoreTemporary: true),
                           penumbra.GetAllMods(), dir => penumbra.QueryTemporaryModSettings(c, dir));
    }

    private ModView View(OverlayEntry entry)
    {
        var dir = entry.ModDirectory;
        var (driver, look) = Driver(presets.Overrides.Governs(dir), gear.Overrides.Governs(dir), designs.IsOverrideActiveFor(dir),
                                    presets.AppliedIdFor(dir), gear.PieceDriving(dir), designs.ActiveDesignId,
                                    () => LookOf(presets.Overrides, dir), () => LookOf(gear.Overrides, dir),
                                    () => LookOf(designs.Overrides, dir));
        return new ModView(dir, entry.ModName, entry.Priority, entry.Metadata, driver, look, presets.ListFor(entry),
                           presets.AppliedIdFor(dir), config.AmbientOcclusionEnabledFor(dir, entry.Metadata.AmbientOcclusion),
                           config.OverlaysVanillaFor(dir), config.OverlaysMenFor(dir));
    }

    private static Look LookOf(OverlayOverrideBag bag, string dir)
        => new(bag.Colors?.GetValueOrDefault(dir), bag.Gear?.GetValueOrDefault(dir), bag.StackOrderFor(dir));

    // ── Running the sections ────────────────────────────────────────────────────

    /// <summary>
    /// Every section under its heading, in order, all started together and given <paramref name="timeout"/> between them. One
    /// that throws or doesn't answer in time leaves a note (the exception's type only: its message may hold a path), and its
    /// late fault is still observed. Never throws.
    /// </summary>
    internal static async Task<string> BuildAsync(IReadOnlyList<(string Title, Func<Task<string>> Read)> sections, TimeSpan timeout)
    {
        var deadline = Task.Delay(timeout);
        var reads = sections.Select(s => Task.Run(s.Read)).ToList();
        var sb = new StringBuilder();
        for (int i = 0; i < reads.Count; i++)
        {
            string body;
            try
            {
                if (!reads[i].IsCompleted && await Task.WhenAny(reads[i], deadline).ConfigureAwait(false) != reads[i])
                {
                    _ = reads[i].ContinueWith(t => _ = t.Exception,
                                              TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    body = string.Create(CultureInfo.InvariantCulture, $"(not read: no answer in {timeout.TotalSeconds:0.##} s)");
                }
                else body = Cut(await reads[i].ConfigureAwait(false), SectionMaxChars);
            }
            catch (Exception ex) { body = $"(could not read: {ex.GetType().Name})"; }
            if (i > 0) sb.AppendLine();
            sb.Append("==== ").Append(sections[i].Title).AppendLine(" ====");
            sb.AppendLine(body.TrimEnd());
        }
        return sb.ToString();
    }

    /// <summary>At most <paramref name="max"/> characters, cut at a line end with a note.</summary>
    internal static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        int at = text.LastIndexOf('\n', max - 1);
        return text[..(at < 0 ? 0 : at + 1)] + "(… cut here: this part is too long)";
    }

    // ── Proteus's own settings ──────────────────────────────────────────────────

    // Not ConfigJson's settings: that text is the saved file. Here an enum is its name, and no type names.
    private static readonly Newtonsoft.Json.JsonSerializerSettings ReportSettings = new() { Converters = { new StringEnumConverter() } };

    /// <summary>The configuration as JSON, for <see cref="ConfigText"/>. The live one only inside its gate, on the framework
    /// thread.</summary>
    internal static string ConfigJsonText(Configuration config) => Newtonsoft.Json.JsonConvert.SerializeObject(config, ReportSettings);

    internal static string ConfigText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var sb = new StringBuilder();
        // A collection's name kept with an auto refit preference outlives the collection, so the scrubber may not know it.
        foreach (var p in doc.RootElement.EnumerateObject())
            if (!LeftOut.Contains(p.Name))
                Render(sb, p.Name, p.Value, 0, name => name == nameof(AutoRefitPreference.CollectionName));
        return sb.ToString();
    }

    private const string NoComposite = "  nothing to show (no finished composite, or one is running)";

    /// <summary>The Settings page's own lists: the skin the overlays are painted onto, and what each overlay reached.</summary>
    internal static string DiagnosticsText(IReadOnlyList<(string GamePath, string Source, bool Settled)> baseSkin,
                                           IReadOnlyList<InertModDiagnosis.ChannelContribution> reach, bool compressionRefused)
    {
        var sb = new StringBuilder();
        if (compressionRefused) sb.AppendLine("Compression is on but not used: this machine encodes too slowly.");
        sb.AppendLine("Base skin:");
        if (baseSkin.Count == 0) sb.AppendLine(NoComposite);
        foreach (var (path, source, settled) in baseSkin)
            // A source outside the mods folder is a full path on the user's disk: its file name is enough.
            sb.AppendLine($"  {Clean(path)}: {Clean(Path.IsPathRooted(source) ? Path.GetFileName(source) : source)}{(settled ? "" : " (not confirmed yet)")}");
        sb.AppendLine("Overlay reach (diffuse, normal, mask):");
        if (reach.Count == 0) sb.AppendLine(NoComposite);
        foreach (var c in reach)
            sb.AppendLine($"  {Clean(c.Material)}: {c.Diffuse}, {c.Normal}, {c.Mask}"
                        + ((c.DiffuseWanted && c.Diffuse == 0) || (c.NormalWanted && c.Normal == 0) ? " (FAILED)" : ""));
        return sb.ToString();
    }

    // ── Bindings ────────────────────────────────────────────────────────────────

    private const string OnlyActiveInFull = "The active ones are given in full. For the others, the mods they switch on; their colours are left out.";

    internal static string DesignBindingsText(IReadOnlyList<DesignBinding> bindings, Guid? active, Configuration config)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Design bindings are {OnOff(config.DesignBindingEnabled)}; follow Glamourer's automation: {OnOff(config.DesignBindingFollowsAutomation)}; "
                    + $"unequip unset slots: {OnOff(config.DesignBindingUnequipUnsetSlots)}; restore the character's other mods: {OnOff(config.DesignBindingRestoresCharacterMods)}");
        if (bindings.Count == 0) return sb.AppendLine("(none)").ToString();
        sb.AppendLine(OnlyActiveInFull).AppendLine("Designs are shown by id: their names are left out.");
        var rest = new StringBuilder();
        foreach (var b in bindings.OrderByDescending(b => b.DesignId == active).ThenByDescending(b => b.CapturedUtc))
        {
            bool full = b.DesignId == active;
            sb.AppendLine($"- design {b.DesignId}{(full ? " ACTIVE" : "")}, saved {Utc(b.CapturedUtc)}, "
                        + $"{b.Mods.Count} Proteus mod(s), {b.CharacterMods.Count} other mod(s)");
            BoundMods(sb, b.Mods, full);
            if (!full || b.CharacterMods.Count == 0) continue;
            sb.AppendLine("  other mods on the character:");
            foreach (var m in b.CharacterMods)
                Setting(sb, $"{Clean(m.ModName ?? "?")} [{Clean(m.ModDirectory)}]", m.Enabled, m.Priority, m.Options, rest);
        }
        return sb.Append(rest).ToString();
    }

    internal static string GearBindingsText(IReadOnlyList<GearBinding> bindings, Func<GearKey, bool> isActive, Configuration config)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Gear bindings are {OnOff(config.GearBindingEnabled)}");
        if (bindings.Count == 0) return sb.AppendLine("(none)").ToString();
        sb.AppendLine(OnlyActiveInFull);
        foreach (var (b, full) in bindings.Select(b => (b, Full: isActive(b.Key))).OrderByDescending(x => x.Full).ThenByDescending(x => x.b.CapturedUtc))
        {
            sb.AppendLine($"- {Clean(b.Slot)} item {b.ItemId} ({Clean(b.ItemName ?? "?")}{(b.ModelSet is { } set ? $", model {set}" : "")})"
                        + $"{(full ? " ACTIVE" : "")}, saved {Utc(b.CapturedUtc)}, {b.Mods.Count} Proteus mod(s)"
                        + (b.SwitchOffOthers ? ", switches every other Proteus mod off" : ""));
            BoundMods(sb, b.Mods, full);
        }
        return sb.ToString();
    }

    private static void BoundMods(StringBuilder sb, IReadOnlyList<ProteusModBinding> mods, bool full)
    {
        foreach (var m in mods)
        {
            if (!m.Enabled) continue;
            Setting(sb, Clean(m.ModDirectory), true, m.Priority, m.Options);
            if (full) LookText(sb, new Look(m.Colors, m.Gear, m.StackOrder), 3);
        }
        if (full && mods.Any(m => !m.Enabled))
            sb.AppendLine($"  switched off: {string.Join(", ", mods.Where(m => !m.Enabled).Select(m => Clean(m.ModDirectory)))}");
    }

    private static void Setting(StringBuilder sb, string name, bool on, int priority, IReadOnlyDictionary<string, List<string>> options,
                                StringBuilder? rest = null)
    {
        sb.AppendLine($"  - {name}: {OnOff(on)}, priority {priority}");
        Options(sb, options, "      ", name, rest);
    }

    /// <summary>How many of a mod's option groups are listed in place. Some mods have thousands, which would bury the others and
    /// push them past <see cref="SectionMaxChars"/>: the rest of theirs goes to the end of the section.</summary>
    internal const int GroupsInPlace = 200;

    /// <param name="rest">Gathers what is past <see cref="GroupsInPlace"/>, under <paramref name="name"/>; null lists all.</param>
    private static void Options(StringBuilder sb, IReadOnlyDictionary<string, List<string>>? options, string indent,
                                string name = "", StringBuilder? rest = null)
    {
        int n = 0;
        foreach (var (group, chosen) in options ?? new Dictionary<string, List<string>>())
        {
            if (rest != null && n++ == GroupsInPlace)
            {
                sb.AppendLine($"{indent}(… {options!.Count - GroupsInPlace} more option groups, at the end of this part)");
                rest.AppendLine($"The other option groups of {name}:");
                (sb, indent) = (rest, "    ");
            }
            sb.AppendLine($"{indent}{Clean(group)}: {(chosen.Count == 0 ? "(nothing)" : string.Join(", ", chosen.Select(Clean)))}");
        }
    }

    // ── Penumbra ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every mod on in the player's collection, highest priority first, as it is in force; the collection's own setting beside
    /// it where a temporary one differs; then the mods on in the collection but held off.
    /// </summary>
    /// <param name="inForce">The settings with temporary ones applied; null when they could not be read.</param>
    /// <param name="own">The collection's own, temporary ones ignored; null when they could not be read.</param>
    /// <param name="hold">Who holds a mod; null when Penumbra can't say.</param>
    internal static string PenumbraText(Guid? collection, IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? inForce,
                                        IReadOnlyDictionary<string, PenumbraBridge.ModSettingsSnapshot>? own,
                                        IReadOnlyDictionary<string, string>? names,
                                        Func<string, PenumbraBridge.TemporaryHold?> hold, bool available = true)
    {
        if (!available) return "(Penumbra is not available)";
        if (collection is not { } id) return "(no player collection: not logged in, or Penumbra could not say)";
        StringBuilder sb = new(), rest = new();
        sb.AppendLine($"Collection {id}");
        if (inForce == null) return sb.AppendLine("(Penumbra did not give this collection's settings)").ToString();
        sb.AppendLine("A mod another plugin locked shows the collection's own setting, and one only such a lock switches on can't be seen here.");
        if (own == null) sb.AppendLine("(the collection's own settings, under temporary ones, could not be read)");

        string Label(string dir) => $"{Clean(names?.GetValueOrDefault(dir) is { Length: > 0 } n ? n : dir)} [{Clean(dir)}]";

        var on = inForce.Where(m => m.Value.Enabled).OrderByDescending(m => m.Value.Priority)
                        .ThenBy(m => m.Key, StringComparer.OrdinalIgnoreCase).ToList();
        sb.AppendLine($"On: {on.Count} of {inForce.Count} configured");
        if (on.Count == 0) sb.AppendLine("(none)");
        foreach (var (dir, s) in on)
        {
            sb.AppendLine($"- {Label(dir)}: priority {s.Priority}{(s.Inherited ? ", inherited" : "")}{HeldBy(hold(dir), s.Temporary)}");
            Options(sb, s.Options, "    ", Label(dir), rest);
            if (own == null || (own.TryGetValue(dir, out var o) && Same(s, o))) continue;
            if (!own.ContainsKey(dir)) { sb.AppendLine("    the collection's own setting: none"); continue; }
            sb.AppendLine($"    the collection's own setting: {OnOff(o.Enabled)}, priority {o.Priority}");
            if (!SameOptions(s.Options, o.Options)) Options(sb, o.Options, "      ", $"{Label(dir)}, the collection's own setting", rest);
        }

        var off = (own ?? inForce).Where(m => m.Value.Enabled && !(inForce.TryGetValue(m.Key, out var f) && f.Enabled))
                                  .OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase).ToList();
        if (off.Count == 0) return sb.Append(rest).ToString();
        sb.AppendLine($"On in the collection, held off: {off.Count}");
        foreach (var (dir, s) in off)
        {
            sb.AppendLine($"- {Label(dir)}: priority {s.Priority}{HeldBy(hold(dir), true)}");
            Options(sb, s.Options, "    ", Label(dir), rest);
        }
        return sb.Append(rest).ToString();
    }

    private static string HeldBy(PenumbraBridge.TemporaryHold? hold, bool temporary) => hold switch
    {
        { Present: true, Locked: true } h => $", locked by {Clean(h.Source)}; what it sets is hidden",
        { Present: true } h => $", held temporarily by {(h.Source.Length > 0 ? Clean(h.Source) : "unknown")}",
        _ => temporary ? ", held temporarily by unknown" : "",
    };

    private static bool Same(PenumbraBridge.ModSettingsSnapshot a, PenumbraBridge.ModSettingsSnapshot b)
        => a.Enabled == b.Enabled && a.Priority == b.Priority && SameOptions(a.Options, b.Options);

    private static bool SameOptions(Dictionary<string, List<string>> a, Dictionary<string, List<string>> b)
        => a.Count == b.Count && a.All(g => b.TryGetValue(g.Key, out var other) && g.Value.ToHashSet().SetEquals(other));

    // ── Proteus mods ────────────────────────────────────────────────────────────

    /// <summary>A mod's colours, gear settings and stack order, from wherever they come.</summary>
    internal sealed record Look(OverlayColorOverride? Colors, OverlayGearOverride? Gear, IReadOnlyList<string>? Stack);

    /// <summary>One enabled Proteus mod, as <see cref="ProteusModsText"/> prints it.</summary>
    /// <param name="Live">What drives its look now; null when its own settings do.</param>
    internal sealed record ModView(string Dir, string Name, int Priority, ProteusMetadata Metadata, string Driver, Look? Live,
                                   IReadOnlyList<PresetService.PresetInfo> Presets, Guid? Pinned,
                                   bool AmbientOcclusion, bool OnVanilla, bool OnMen);

    /// <summary>Who supplies a mod's look now, and that look. The order is <see cref="OverlayEditRouter.Route"/>'s, the
    /// composite's own; nothing here decides it.</summary>
    internal static (string Text, Look? Look) Driver(bool presetGoverns, bool gearGoverns, bool designGoverns,
                                                     Guid? preset, GearKey? piece, Guid? design,
                                                     Func<Look> presetLook, Func<Look> gearLook, Func<Look> designLook)
        => OverlayEditRouter.Route(presetGoverns, gearGoverns) switch
        {
            EditTarget.Preset                         => ($"preset {preset}", presetLook()),
            EditTarget.GearBinding                    => ($"gear binding {(piece is { } p ? Clean(p.ToString()) : "?")}", gearLook()),
            EditTarget.DesignOrMetadata when designGoverns => ($"design binding {design}", designLook()),
            _                                         => ("the mod's own settings", null),
        };

    private static readonly JsonSerializerOptions ModelJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() },
    };

    internal static string ProteusModsText(IReadOnlyList<ModView> mods, bool complete)
    {
        var sb = new StringBuilder();
        if (!complete) sb.AppendLine("(not every mod could be read: some may be missing)");
        if (mods.Count == 0) return sb.AppendLine("(none)").ToString();
        sb.AppendLine("The contents of presets that aren't pinned are left out, and so are the names of presets users made.");
        foreach (var m in mods.OrderByDescending(m => m.Priority).ThenBy(m => m.Dir, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"- {Clean(m.Name)} [{Clean(m.Dir)}]: priority {m.Priority}");
            sb.AppendLine($"  ambient occlusion: {OnOff(m.AmbientOcclusion)}; on vanilla bodies: {OnOff(m.OnVanilla)}; on men: {OnOff(m.OnMen)}");
            sb.AppendLine($"  look now from: {m.Driver}");
            if (m.Live is { } live) LookText(sb, live, 2);
            if (m.Presets.Count > 0) sb.AppendLine("  presets:");
            foreach (var p in m.Presets)
                sb.AppendLine($"    - {(p.Source == PresetSource.Pack ? $"{p.Id}, the pack's \"{Clean(p.Name)}\"" : $"{p.Id}, made by the user")}{(p.Id == m.Pinned ? " PINNED" : "")}");
            Render(sb, "the mod's own settings", JsonSerializer.SerializeToElement(m.Metadata, ModelJson), 1,
                   name => name is nameof(ProteusMetadata.Author) or nameof(ProteusMetadata.Presets));
        }
        return sb.ToString();
    }

    private static void LookText(StringBuilder sb, Look look, int depth)
    {
        if (look.Colors != null) Render(sb, "colours", JsonSerializer.SerializeToElement(look.Colors, ModelJson), depth, _ => false);
        if (look.Gear != null) Render(sb, "gear", JsonSerializer.SerializeToElement(look.Gear, ModelJson), depth, _ => false);
        if (look.Stack is { Count: > 0 } stack) sb.Append(' ', depth * 2).AppendLine($"stack order: {string.Join(", ", stack.Select(Clean))}");
    }

    // ── Writing values ──────────────────────────────────────────────────────────

    private static string OnOff(bool on) => on ? "on" : "off";

    private static string Utc(DateTime at) => at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>A string as it is, on one line: no value can start a line of its own and pass for a heading. The NUL that
    /// separates a stack key's parts becomes " / ".</summary>
    internal static string Clean(string s)
    {
        if (!s.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')) return s;
        var sb = new StringBuilder(s.Length + 4);
        foreach (char c in s)
            if (c == '\0') sb.Append(" / ");
            else sb.Append(char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c);
        return sb.ToString();
    }

    /// <summary>
    /// One value under its name, two spaces in per level: on the same line when short, else a line per member. Written from
    /// the values themselves, never from JSON text (see the class).
    /// </summary>
    /// <param name="skip">Member names left out, at any depth below this value.</param>
    internal static void Render(StringBuilder sb, string name, JsonElement value, int depth, Func<string, bool> skip)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return;
        sb.Append(' ', depth * 2).Append(Clean(name)).Append(':');
        Body(sb, value, depth, skip);
    }

    private static void Body(StringBuilder sb, JsonElement value, int depth, Func<string, bool> skip)
    {
        var line = new StringBuilder();
        if (OneLine(line, value, skip) || value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            sb.Append(' ').Append(line).AppendLine();
            return;
        }
        sb.AppendLine();
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in value.EnumerateObject())
                if (!skip(p.Name)) Render(sb, p.Name, p.Value, depth + 1, skip);
            return;
        }
        foreach (var item in value.EnumerateArray())
        {
            sb.Append(' ', (depth + 1) * 2).Append('-');
            Body(sb, item, depth + 1, skip);
        }
    }

    /// <summary>The value on one line; false once it is too long for that (a lone string or number is always whole).</summary>
    private static bool OneLine(StringBuilder line, JsonElement value, Func<string, bool> skip)
    {
        bool first = true;
        switch (value.ValueKind)
        {
            case JsonValueKind.String: line.Append(Clean(value.GetString()!)); break;
            case JsonValueKind.Number: line.Append(value.ToString()); break;
            case JsonValueKind.True: line.Append("on"); break;
            case JsonValueKind.False: line.Append("off"); break;
            case JsonValueKind.Object:
                line.Append('{');
                foreach (var p in value.EnumerateObject())
                {
                    if (skip(p.Name) || p.Value.ValueKind == JsonValueKind.Null) continue;
                    line.Append(first ? " " : ", ").Append(Clean(p.Name)).Append(": ");
                    first = false;
                    if (!OneLine(line, p.Value, skip)) return false;
                }
                line.Append(first ? "}" : " }");
                break;
            case JsonValueKind.Array:
                line.Append('[');
                foreach (var item in value.EnumerateArray())
                {
                    if (!first) line.Append(", ");
                    first = false;
                    if (!OneLine(line, item, skip)) return false;
                }
                line.Append(']');
                break;
            default: line.Append("none"); break;
        }
        return line.Length <= OneLineMax;
    }
}
