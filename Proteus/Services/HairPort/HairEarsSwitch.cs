using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CheapLoc;

namespace Proteus.Services;

/// <summary>Which of a Miqo'te race's two lines a hairstyle has a port for.</summary>
[Flags]
internal enum HairLines { None = 0, Plain = 1, Ears = 2, Both = Plain | Ears }

/// <summary>
/// The on/off switch for the ears of hair ports, as an option group of the mod — the one place that knows it. A port with
/// ears is the plain port with the ears' meshes at its end, each tagged with an attribute of its race and hairstyle
/// (<see cref="Attribute"/>), so one model serves both: Penumbra hides a tagged part while an option says so.
/// <para/>
/// One group per mod, "On" and "Off", every race and hairstyle ported both ways in each. It is found by its entries, never
/// by its name, so the user may rename it; an author's group of the same name is never written. Appended, never inserted,
/// since Penumbra keeps a mod's settings by group position; and never deleted: Penumbra fails to reload a mod with saved
/// settings that lost a group (seen in game 2027-01-01). With nothing to switch it stays, on an attribute nothing carries.
/// </summary>
internal static class HairEarsSwitch
{
    private const string Prefix = "atrx_proteus_ears_";

    /// <summary>What an option of a switch with nothing to switch holds: it marks the option as ours, and which side it is.</summary>
    internal const string Neutral = Prefix + "none";

    /// <summary>In English whatever the language: they travel with the mod.</summary>
    internal const string GroupName = "Miqo'te ears", OnName = "On", OffName = "Off";

    /// <summary>The attribute on the ears of a race's port of a hairstyle. Penumbra takes up to 30 characters.</summary>
    internal static string Attribute(ushort race, int id) => $"{Prefix}c{race:D4}h{id:D4}";

    private static string? AttributeOf(string targetGamePath)
        => HairPortPlan.Parse(targetGamePath) is { } t ? Attribute(t.Race, t.Id) : null;

    private static ushort RaceOf(string attribute) => ushort.Parse(attribute.AsSpan(Prefix.Length + 1, 4));

    /// <summary>What a mod's ports and switch were before a save or an undo changed them, as attributes.</summary>
    /// <param name="HasEntries">Some group of the mod is, or was, the switch.</param>
    /// <param name="Paired">With an entry in both options.</param>
    /// <param name="Eared">With an eared port.</param>
    /// <param name="Unknown">With a hairstyle in the mod that no port is recorded for — the author's, or a port whose record
    /// was lost, which the switch still works on.</param>
    internal sealed record State(bool HasEntries, IReadOnlySet<string> Paired, IReadOnlySet<string> Eared, IReadOnlySet<string> Unknown)
    {
        /// <summary>Whether the ears of a port of ours can be switched.</summary>
        public bool Switched(string attribute) => Paired.Contains(attribute) && Eared.Contains(attribute);
    }

    internal static State Look(IReadOnlyList<HairPortPlan.Owner> owners, HairPortRecord record)
    {
        var eared = Eared(record);
        var on = new List<(string Group, int Option, string Attribute)>();
        var off = new List<(string Group, int Option, string Attribute)>();
        bool any = false;
        for (int i = 0; i < owners.Count; i++)
            foreach (var m in owners[i].Manipulations ?? [])
                if (Read(m) is { } e)
                {
                    any = true;
                    if (string.Equals(owners[i].Type, "Single", StringComparison.OrdinalIgnoreCase))
                        (e.On ? on : off).Add((owners[i].Group, i, e.Attribute));
                }
        var paired = on.Where(a => off.Any(b => b.Attribute == a.Attribute && b.Group == a.Group && b.Option != a.Option))
                       .Select(a => a.Attribute).ToHashSet(StringComparer.Ordinal);
        var unknown = !any ? [] : owners.SelectMany(o => o.Files).Select(f => AttributeOf(f.Key)).OfType<string>()
                                        .ToHashSet(StringComparer.Ordinal);
        unknown.ExceptWith(Recorded(record, _ => true));
        return new State(any, paired, eared, unknown);
    }

    private static HashSet<string> Eared(HairPortRecord record) => Recorded(record, e => e.Ears > 0);

    private static HashSet<string> Recorded(HairPortRecord record, Func<HairPortRecord.Entry, bool> which)
        => record.Ports.Where(which).Select(e => AttributeOf(e.TargetGamePath)).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Which lines the race of <paramref name="target"/> has from the hairstyle at <paramref name="source"/> — the one
    /// answer, for the list, the Port button and the test harness. Ports may differ from option to option: one with ears
    /// makes them all that line's.
    /// </summary>
    internal static HairLines LinesOf(IReadOnlyList<HairPortPlan.Owner> owners, HairPortRecord record, string source, string target)
    {
        var ports = record.Ports.Where(e => e.TargetGamePath.Equals(target, StringComparison.OrdinalIgnoreCase)
                                            && e.SourceGamePath.Equals(source, StringComparison.OrdinalIgnoreCase)).ToList();
        if (ports.Count == 0) return HairLines.None;
        if (!ports.Any(e => e.Ears > 0)) return HairLines.Plain;
        return AttributeOf(target) is { } attribute && Look(owners, record).Switched(attribute) ? HairLines.Both : HairLines.Ears;
    }

    /// <summary>The switch's group name as the mod has it; null without one.</summary>
    internal static string? GroupOf(IReadOnlyList<HairPortPlan.Owner> owners)
        => owners.FirstOrDefault(o => (o.Manipulations ?? []).Any(m => Read(m) != null))?.Group;

    /// <param name="Group">The group's name in the mod.</param>
    /// <param name="Added">The races that can be switched now and could not before.</param>
    /// <param name="Written">The manifest was changed.</param>
    /// <param name="Error">Why it could not be changed; null when it was, or needed no change.</param>
    /// <param name="MayBeOff">Races were added to a switch the mod already had, which the user may have set to Off.</param>
    internal sealed record Result(string Group, IReadOnlyList<ushort> Added, bool Written, string? Error, bool MayBeOff = false);

    /// <summary>The line for a <see cref="Result.Error"/>.</summary>
    internal static string Failed(string why)
        => string.Format(ProteusLoc.Localize("HairPort.Studio.EarsSwitchFailed.Fmt", "The switch for the ears could not be changed: {0}"), why);

    /// <summary>A test seam: called before the group is written; it may throw to stand for a manifest that can't
    /// be written. Per thread. Never set outside tests.</summary>
    [ThreadStatic] internal static Action? BeforeWrite;

    /// <summary>
    /// Bring the group in line with the ports just saved or taken out. A race switched before stays switched while it has
    /// an eared port, or while nothing is recorded of it; one in <paramref name="add"/> becomes so; one whose option the user deleted stays as they left it until
    /// it is asked for; every other entry goes. Null when there was nothing to do. Never throws: the ports are already
    /// in, so what went wrong is said in <see cref="Result.Error"/>. The caller holds <see cref="ModManifestLock.Gate"/>.
    /// </summary>
    /// <param name="record">The ports as they are now.</param>
    /// <param name="before">What <see cref="Look"/> said before they changed.</param>
    /// <param name="add">The targets (game paths) asked for both ways.</param>
    internal static Result? Sync(string modRoot, HairPortRecord record, State before, IReadOnlyCollection<string> add)
    {
        var eared = Eared(record);
        var asked = add.Select(AttributeOf).OfType<string>().Where(eared.Contains).Distinct(StringComparer.Ordinal).ToList();
        if (!before.HasEntries && asked.Count == 0) return null;

        string name = GroupName;
        try
        {
            var recorded = Recorded(record, _ => true);
            bool Stays(string a) => before.Eared.Contains(a) ? eared.Contains(a)
                                  : before.Unknown.Contains(a) && (eared.Contains(a) || !recorded.Contains(a));
            var hold = before.Paired.Where(Stays).Union(asked, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var added = asked.Where(a => !before.Switched(a)).Order(StringComparer.Ordinal).Select(RaceOf).Distinct().ToList();
            var raw = PenumbraModMeta.ReadRawGroupsForWrite(modRoot);
            var ours = Enumerable.Range(0, raw.Count).Where(i => OptionsOf(raw[i]).Any(o => o.Entries.Count > 0)).ToList();
            if (ours.Count == 0)
            {
                if (hold.Count == 0) return null;
                name = FreeName(raw);
                BeforeWrite?.Invoke();
                PenumbraModMeta.WriteFileOptionGroup(modRoot, name, _ => 0, [NewOption(OnName, true, hold), NewOption(OffName, false, hold)], 0);
                return new Result(name, added, true, null);
            }

            int at = ours[0];
            var group = raw[at];
            name = NameOf(group);
            var options = OptionsOf(group);
            // One the user deleted the other half of is theirs to leave so, as long as it is the same ports' switch.
            var half = options.SelectMany(o => o.Entries).Select(e => e.Attribute)
                              .Where(a => !hold.Contains(a) && Stays(a)).ToHashSet(StringComparer.Ordinal);

            bool changed = false;
            var write = new List<PenumbraModMeta.FileOption>();
            foreach (var o in options)
            {
                if (o.Entries.Count == 0) { write.Add(o.Option); continue; }
                var want = o.Entries.Select(e => e.Attribute).Where(a => hold.Contains(a) || half.Contains(a))
                                    .Concat(hold).Distinct(StringComparer.Ordinal).ToList();
                if (want.Count == 0) want.Add(Neutral);
                if (want.SequenceEqual(o.Entries.Select(e => e.Attribute))) { write.Add(o.Option); continue; }
                changed = true;
                write.Add(o.Option with { Manipulations = [.. o.Others, .. want.Select(a => Entry(a, o.On))] });
            }

            int defaultIndex = NumberOf(group, "DefaultSettings");
            if (asked.Count > 0)
                foreach (bool side in new[] { true, false })
                    if (!options.Any(o => o.Entries.Count > 0 && o.On == side))
                    {
                        if (side) defaultIndex = write.Count;
                        write.Add(NewOption(FreeOption(write, side ? OnName : OffName), side, hold));
                        changed = true;
                    }

            bool works = ours.Count == 1 && name.Length > 0
                         && string.Equals(PenumbraModMeta.TypeOf(group), "Single", StringComparison.OrdinalIgnoreCase);
            // Entries left from before (an older build took the ports out) work again: nothing to write, but worth saying.
            if (!changed && (works || added.Count == 0))
                return added.Count > 0 ? new Result(name, added, false, null, MayBeOff: true) : null;
            bool mine = works && raw.Count(g => string.Equals(NameOf(g), name, StringComparison.OrdinalIgnoreCase)) == 1;
            if (!mine)
                return new Result(name, [], false, string.Format(ProteusLoc.Localize("HairPort.EarsSwitch.LeftAlone.Fmt",
                    "the option group \"{0}\" was changed, or another has the same name, so it was left alone. Its Off may still hide the ears: set it to On, or delete it in Penumbra"), name));

            BeforeWrite?.Invoke();
            PenumbraModMeta.WriteFileOptionGroup(modRoot, name, _ => NumberOf(group, "Priority"), write, defaultIndex);
            return new Result(name, added, true, null, MayBeOff: added.Count > 0);
        }
        catch (Exception ex)
        {
            return new Result(name, [], false, ex.Message);
        }
    }

    /// <param name="Entries">Our entries in it.</param>
    /// <param name="Others">Its other metadata edits.</param>
    private sealed record GroupOption(PenumbraModMeta.FileOption Option, IReadOnlyList<(string Attribute, bool On)> Entries,
                                      IReadOnlyList<object> Others)
    {
        /// <summary>Which side of the switch it is.</summary>
        public bool On => Entries[0].On;
    }

    private static List<GroupOption> OptionsOf(JsonElement group)
    {
        if (group.ValueKind != JsonValueKind.Object || PenumbraModMeta.FileOptionsOf(group) is not { } options) return [];
        return options.Select(o =>
        {
            var entries = new List<(string, bool)>();
            var others = new List<object>();
            foreach (var m in o.Manipulations ?? [])
                if (m is JsonElement e && Read(e) is { } entry) entries.Add(entry); else others.Add(m);
            return new GroupOption(o, entries, others);
        }).ToList();
    }

    private static PenumbraModMeta.FileOption NewOption(string name, bool on, IEnumerable<string> attributes)
        => new(name, new Dictionary<string, string>(), [.. attributes.Select(a => Entry(a, on))]);

    private static object Entry(string attribute, bool on)
        => new { Type = "Atr", Manipulation = new { Slot = "Hair", Attribute = attribute, Entry = on } };

    /// <summary>A metadata edit when it is one of ours: a race's and hairstyle's, or the neutral one.</summary>
    private static (string Attribute, bool On)? Read(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("Type", out var type) || type.ValueKind != JsonValueKind.String
            || !string.Equals(type.GetString(), "Atr", StringComparison.OrdinalIgnoreCase)
            || !m.TryGetProperty("Manipulation", out var e) || e.ValueKind != JsonValueKind.Object
            || !e.TryGetProperty("Attribute", out var a) || a.ValueKind != JsonValueKind.String
            || !e.TryGetProperty("Entry", out var v) || v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
        string attribute = a.GetString()!;
        return attribute == Neutral || IsRace(attribute) ? (attribute, v.GetBoolean()) : null;
    }

    private static bool IsRace(string attribute)
        => attribute.Length == Prefix.Length + 10 && attribute.StartsWith(Prefix, StringComparison.Ordinal)
           && attribute[Prefix.Length] == 'c' && attribute[Prefix.Length + 5] == 'h'
           && attribute.AsSpan(Prefix.Length + 1, 4).IndexOfAnyExceptInRange('0', '9') < 0
           && attribute.AsSpan(Prefix.Length + 6, 4).IndexOfAnyExceptInRange('0', '9') < 0;

    private static string NameOf(JsonElement group)
        => group.ValueKind == JsonValueKind.Object && group.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString()! : "";

    /// <summary>A number of the group's; Penumbra leaves a zero out.</summary>
    private static int NumberOf(JsonElement group, string key)
        => group.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    private static string FreeName(IReadOnlyList<JsonElement> groups)
        => Free(GroupName, n => groups.Any(g => string.Equals(NameOf(g), n, StringComparison.OrdinalIgnoreCase)));

    private static string FreeOption(IReadOnlyList<PenumbraModMeta.FileOption> options, string name)
        => Free(name, n => options.Any(o => string.Equals(o.Name, n, StringComparison.OrdinalIgnoreCase)));

    private static string Free(string name, Func<string, bool> taken)
    {
        string free = name;
        for (int i = 2; taken(free); i++) free = $"{name} {i}";
        return free;
    }
}
