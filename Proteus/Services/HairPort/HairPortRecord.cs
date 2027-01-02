using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Proteus.Services;

/// <summary>
/// Which hair ports Proteus added to a mod, so they can be told apart from the author's files, remade when out of date
/// and undone. Kept as <c>Proteus/hairport.json</c> INSIDE the mod, so it travels with the files it names.
/// </summary>
internal sealed class HairPortRecord
{
    public const string RecordFile = "hairport.json";

    [JsonPropertyName("Version")] public int Version { get; set; } = 1;

    [JsonPropertyName("Ports")] public List<Entry> Ports { get; set; } = [];

    /// <summary>Game paths (lower case) the user undid an automatic port of, which are not ported automatically
    /// again; see <see cref="HairPortPlan.DeclineKey"/>. Persisted, so an undo outlives the session.</summary>
    [JsonPropertyName("Declined")] public List<string> Declined { get; set; } = [];

    /// <summary>The record file is there but could not be read: nothing may be saved over it or undone from it.</summary>
    [JsonIgnore] public bool Unreadable { get; private set; }

    /// <summary>Why a write refuses an <see cref="Unreadable"/> record.</summary>
    public static string UnreadableMessage => ProteusLoc.Localize("HairPort.Refused.RecordUnreadable",
        "Proteus's record of this mod's hair ports (Proteus/hairport.json) could not be read, so nothing was changed.");

    /// <summary>One port: one model published from one place in the mod, with the materials it needed.</summary>
    public sealed class Entry
    {
        /// <summary>The group the port is published from; "" for the default data.</summary>
        [JsonPropertyName("Group")] public string Group { get; set; } = "";
        [JsonPropertyName("Option")] public string Option { get; set; } = "";
        [JsonPropertyName("SourceGamePath")] public string SourceGamePath { get; set; } = "";
        /// <summary>The author's file the port was made from, mod-relative.</summary>
        [JsonPropertyName("SourceFile")] public string SourceFile { get; set; } = "";
        [JsonPropertyName("SourceSha8")] public string SourceSha8 { get; set; } = "";
        [JsonPropertyName("TargetGamePath")] public string TargetGamePath { get; set; } = "";
        /// <summary>The port, mod-relative, under <see cref="HairPortPlan.Folder"/>.</summary>
        [JsonPropertyName("File")] public string File { get; set; } = "";
        /// <summary>Material redirects the port added beside it: game path to mod-relative file.</summary>
        [JsonPropertyName("Materials")] public Dictionary<string, string> Materials { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The extra skeleton (<c>Est</c> entry) the port added for its race beside it; 0 for none. With
        /// <see cref="SkeletonFrom"/>, the slot of its race the carried skeleton is published at.</summary>
        [JsonPropertyName("Est")] public int Est { get; set; }
        /// <summary>The source race's skeleton the port carries, published among <see cref="Materials"/> at slot
        /// <see cref="Est"/> of its race; 0 for none. Ports made before it existed read 0, as they carry none. With
        /// <see cref="Est"/> 0, a port from before the game's table of hairstyle skeletons was read, carrying it at the
        /// hairstyle's own number — where the race may not load it (<see cref="HairPortSkeleton.Current"/>).</summary>
        [JsonPropertyName("SkeletonFrom")] public int SkeletonFrom { get; set; }
        /// <summary>The port has the ears of the game's own Miqo'te hairstyle on it: the <see cref="HairEars.Version"/> they
        /// were made with (1: untagged, so no option can hide them), 0 for none. A build without it drops it on writing; see
        /// <see cref="Read"/>.</summary>
        [JsonPropertyName("Ears")] public int Ears { get; set; }
        /// <summary>Made on equip rather than in Studio.</summary>
        [JsonPropertyName("Auto")] public bool Auto { get; set; }
        [JsonPropertyName("PortVersion")] public int PortVersion { get; set; }

        public HairPortPlan.Owner Owner => new(Group, Option, "", new Dictionary<string, string>());
    }

    private static string PathOf(string modRoot)
        => Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);

    /// <summary>Whether the mod has a record at all — a cheap look before reading one.</summary>
    internal static bool Exists(string modRoot) => File.Exists(PathOf(modRoot));

    /// <summary>
    /// The mod's record, with every entry whose redirect is no longer in the manifest dropped — the author updated the
    /// mod, or the user removed the port by hand. Nothing is dropped when the manifest cannot be read: unknown is not
    /// gone. Empty, never null, when there is no record.
    /// </summary>
    public static HairPortRecord Read(string modRoot)
    {
        HairPortRecord record;
        try
        {
            var path = PathOf(modRoot);
            record = File.Exists(path)
                ? JsonSerializer.Deserialize<HairPortRecord>(File.ReadAllText(path)) ?? new HairPortRecord()
                : new HairPortRecord();
        }
        // Unknown is not gone: a record that is there but cannot be read is never written over, or every port it names
        // would be left untracked and every undo it remembers forgotten.
        catch (Exception) { record = new HairPortRecord { Unreadable = true }; }
        record.Ports ??= [];
        record.Declined ??= [];
        // A record the mod shipped may hold anything: an entry with no port file is no port.
        int dropped = record.Ports.RemoveAll(e => e == null || string.IsNullOrWhiteSpace(e.File));
        foreach (var e in record.Ports)
        {
            e.File = Rel(e.File);
            e.SourceFile = Rel(e.SourceFile ?? "");
            // Game paths with forward slashes, as every comparison of them expects (the builder, the writer, the panel):
            // case is compared without regard to it everywhere, slashes are not.
            e.SourceGamePath = (e.SourceGamePath ?? "").Replace('\\', '/');
            e.TargetGamePath = (e.TargetGamePath ?? "").Replace('\\', '/');
            e.Materials = new Dictionary<string, string>(
                (e.Materials ?? []).Where(p => p.Value != null).ToDictionary(p => p.Key, p => Rel(p.Value)), StringComparer.OrdinalIgnoreCase);
        }

        // The record ships inside the mod, so its author controls it — and the manifest too, so agreeing with it proves
        // nothing: a port whose file (or source file) is outside the mod is dropped, as is a material redirect to one
        // outside it (ModPath). Before the owner filter, so a remake never writes where such an entry says.
        dropped += record.Ports.RemoveAll(e => !ModPath.TryResolve(modRoot, e.File, out _)
                                                  || e.SourceFile.Length > 0 && !ModPath.TryResolve(modRoot, e.SourceFile, out _));
        foreach (var e in record.Ports)
            foreach (var key in e.Materials.Where(m => !ModPath.TryResolve(modRoot, m.Value, out _)).Select(m => m.Key).ToList())
            {
                e.Materials.Remove(key);
                dropped++;
            }
        ModPath.NoteDropped("hair ports", modRoot, dropped);

        // A build from before ports had ears writes the record back without that: told again from the ears' own material,
        // which only such a port of this race has, in a file of ours. Which version is not known: the first, so it is remade.
        foreach (var e in record.Ports)
        {
            e.Ears = Math.Max(0, e.Ears);
            if (e.Ears == 0 && HairPortPlan.Parse(e.TargetGamePath) is { } t
                && e.Materials.Any(m => HairMaterialPath.IsEarsName(m.Key) && HairMaterialPath.OwnRace(m.Key) == t.Race
                                        && HairPortPlan.IsPortFile(m.Value)))
                e.Ears = 1;
        }

        if (record.Ports.Count > 0 && HairPortPlan.ReadOwners(modRoot) is { } owners)
            record.Ports.RemoveAll(e => !owners.Any(o => HairPortPlan.Same(o, e.Owner)
                                                       && HairPortPlan.FileFor(o, e.TargetGamePath) is { } rel
                                                       && Rel(rel).Equals(e.File, StringComparison.OrdinalIgnoreCase)));
        return record;
    }

    public static void Write(string modRoot, HairPortRecord record)
    {
        var path = PathOf(modRoot);
        if (record.Ports.Count == 0 && record.Declined.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PenumbraModMeta.AtomicWrite(path, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>The one spelling of a mod-relative path compared here: forward slashes. Penumbra writes back.</summary>
    public static string Rel(string rel) => rel.Replace('\\', '/');
}
