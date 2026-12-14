using System;
using System.Collections.Generic;
using System.IO;
using CheapLoc;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>
/// Makes the mod a refit of the GAME'S OWN gear goes into — one per item, which is what a garment with no mod behind
/// it has no other home for.
/// <para/>
/// It makes the folder and registers it, and stops there: the refit itself is written by
/// <see cref="BodyRetargetWriter"/>, exactly as it is written into somebody else's mod. That is the whole design —
/// the group, the file-less <c>Original</c> option, the record and the undo are one implementation and not two. In a
/// mod created here <c>Original</c> reads even better than it does elsewhere: picking it gives the player the game's
/// own coat back.
/// <para/>
/// It also makes the mod the game's gear is EDITED in — switches, the brush, a moved part — named after the item and
/// <see cref="EditQualifier"/> instead of a body, and seeded with the drawn model by <see cref="AddGameModel"/>.
/// </summary>
/// <param name="ownedByAutoRefit">The automatic refit's instance: its registrations are the batch's own writes, held
/// with the batch's other composites until it ends (see <see cref="CompositorService.ExpectOwnRefitWrite"/>). The
/// Studio's instance leaves this off and composites as before.</param>
internal sealed class RefitModService(PenumbraBridge penumbra, CompositorService compositor, IPluginLog log,
                                      bool ownedByAutoRefit = false)
{
    /// <param name="Root">The mod folder, for <see cref="BodyRetargetWriter"/>.</param>
    /// <param name="Dir">Its name under Penumbra's mods root, for the IPC calls that take one.</param>
    /// <param name="Made">The folder is new this call, rather than one found from before.</param>
    internal readonly record struct Result(bool Ok, string Root, string Dir, string Message, bool Made = false);

    /// <summary>
    /// What stands where a body name would in the name of the mod the game's gear is edited in: "Coat — Proteus edit".
    /// Not localised, because <see cref="Find"/> matches it — a translated one would make a second mod after a
    /// language change, with the edits stranded in the first.
    /// </summary>
    internal const string EditQualifier = "Proteus edit";

    /// <summary>
    /// Put a model of the game's own into <paramref name="root"/>, published at the path the game draws it from, so
    /// the mod draws exactly what the game did and every tool can then edit it as a mod's file. A model already
    /// there is kept — it may carry edits — and only a missing redirect is put back.
    /// <para/>
    /// The file sits at its game path inside the mod, which is how modders lay a mod out and cannot collide.
    /// Pure filesystem, so it is testable without the game.
    /// </summary>
    /// <returns>True when anything was written, so the caller knows Penumbra has to reload the mod.</returns>
    internal static bool AddGameModel(string root, string gamePath, byte[] bytes)
    {
        string rel = gamePath.Replace('\\', '/');
        string file = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        bool changed = false;
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            PenumbraModMeta.AtomicWrite(file, bytes);
            changed = true;
        }

        // A fresh manifest has no default data at all, which reads as unknown; that is empty. An unreadable manifest
        // is not, and writing over it would drop whatever it held.
        var data = PenumbraModMeta.TryReadDefaultData(root)
                ?? (PenumbraModMeta.HasReadableManifest(root)
                        ? (new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), new List<object>())
                        : throw new InvalidDataException(string.Format(ProteusLoc.Localize("Refit.Error.RedirectsUnreadable.Fmt",
                            "Could not read the redirects of {0}."), root)));
        if (data.Files.TryGetValue(rel, out var at) && string.Equals(at.Replace('\\', '/'), rel, StringComparison.OrdinalIgnoreCase))
            return changed;

        data.Files[rel] = rel;
        PenumbraModMeta.WriteRedirects(root, Path.GetFileName(root), data.Files, manipulations: data.Manipulations);
        return true;
    }

    /// <summary>
    /// What the mod is called: the item, then the body it was refitted onto. Both halves matter — the same coat
    /// refitted onto two bodies is two mods, and one of them is not "the other one".
    /// </summary>
    internal static string NameFor(string itemName, string bodyName) => $"{itemName} — {bodyName}";

    /// <summary>The folder name that mod would take, or null when the name has nothing usable in it.</summary>
    internal static string? DirFor(string modName)
    {
        string? dir = ModCreationService.Sanitize(modName);
        return dir != null && !string.Equals(dir, SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase)
            ? dir
            : null;
    }

    /// <summary>
    /// The root of the mod already holding this item's refits, or null. No IPC and no writing, so the panel may ask
    /// every time the body changes.
    /// <para/>
    /// A folder whose name matches is not enough: <see cref="ModCreationService.Sanitize"/> drops apostrophes and
    /// dashes, so two items can sanitise alike, and merging two garments into one mod would be silent and wrong. The
    /// manifest's own name is what decides — the NUMBERED one, because that is what <see cref="Ensure"/> wrote into
    /// the mod it had to number. Comparing against the bare name instead finds a numbered mod never, and then every
    /// save makes another: "(2)", "(3)", with the refits scattered behind them.
    /// </summary>
    internal static string? Find(string modsRoot, string itemName, string bodyName)
    {
        string want = NameFor(itemName, bodyName);
        for (int n = 1; n <= MaxNames; n++)
        {
            string name = Numbered(want, n);
            if (DirFor(name) is not { } dir) return null;
            string root = Path.Combine(modsRoot, dir);
            if (!Directory.Exists(root)) return null;                 // nothing beyond here either: they are made in order
            if (string.Equals(NameOf(root), name, StringComparison.Ordinal)) return root;
        }
        return null;
    }

    /// <summary>
    /// Find that mod or make it: the folder, a manifest, and the registration Penumbra needs before anything may be
    /// written into it as a group.
    /// <para/>
    /// Framework thread only — it is Penumbra IPC. Enabling is left to <see cref="Pump"/> across frames, the way
    /// <c>ModCreationService</c> does it, because <c>AddMod</c> is asynchronous and a settings write that lands while
    /// Penumbra is still building the mod is discarded.
    /// </summary>
    /// <param name="fill">
    /// Writes a NEW mod's contents before Penumbra is told about it, so it is loaded whole rather than reloaded half
    /// way through registering. Not called for a mod that was found; the caller fills that and reloads it.
    /// </param>
    /// <param name="description">The manifest's description; a refit's when null.</param>
    /// <param name="folder">
    /// The folder in Penumbra's mod list a NEW mod is filed under, or null for the top level. A mod that was found
    /// stays wherever the player has since put it.
    /// </param>
    internal Result Ensure(string itemName, string bodyName, Action<string>? fill = null, string? description = null,
                           string? folder = null)
    {
        if (penumbra.GetModDirectory() is not { Length: > 0 } modsRoot)
            return new(false, "", "", ProteusLoc.Localize("Service.NoPenumbraDir", "Penumbra's mod directory isn't available."));

        if (Find(modsRoot, itemName, bodyName) is { } already)
            return new(true, already, Path.GetFileName(already), "");

        string want = NameFor(itemName, bodyName);

        // The first name whose folder is free. A taken one belongs to another item that sanitised the same way —
        // Find has already ruled out its being ours.
        if (FreeName(modsRoot, want) is not { } free)
            return new(false, "", "", string.Format(ProteusLoc.Localize("Refit.Error.NoName.Fmt",
                "Couldn't find a free mod name for \"{0}\"."), want));
        var (dirName, modName) = free;

        string root = Path.Combine(modsRoot, dirName);
        try
        {
            Directory.CreateDirectory(root);
            WriteScaffold(root, modName, description ?? string.Format(ProteusLoc.Localize("Refit.Mod.Description.Fmt",
                "{0}, refitted by Proteus."), itemName));
            fill?.Invoke(root);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Proteus] refit mod write failed for {0}", dirName);
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { /* best effort */ }
            return new(false, "", "", string.Format(ProteusLoc.Localize("Create.Error.WriteFailed.Fmt",
                "Failed to write the mod: {0}"), ex.Message));
        }

        // Roll the folder back so the name is free to retry.
        var made = Register(root, dirName, modName, folder,
            () => { try { Directory.Delete(root, true); } catch { /* best effort */ } });
        if (made.Ok) log.Information("[Proteus] made refit mod {0} for {1}", dirName, want);
        return made;
    }

    /// <summary>
    /// The first of <paramref name="want"/>, "<paramref name="want"/> (2)" … whose folder under
    /// <paramref name="modsRoot"/> is free, with that folder's name; null when none of the first <see cref="MaxNames"/>
    /// is, or the name has nothing usable in it. Pure filesystem.
    /// </summary>
    internal static (string Dir, string Name)? FreeName(string modsRoot, string want)
    {
        for (int n = 1; n <= MaxNames; n++)
        {
            string candidate = Numbered(want, n);
            if (DirFor(candidate) is not { } dir) return null;
            if (Directory.Exists(Path.Combine(modsRoot, dir))) continue;
            return (dir, candidate);
        }
        return null;
    }

    /// <summary>
    /// Tell Penumbra about a mod folder already written at <paramref name="root"/>, then queue it for
    /// <see cref="Pump"/> to file under <paramref name="folder"/> and switch on. Framework thread only.
    /// </summary>
    /// <param name="rollback">Run when Penumbra refuses the mod, so its folder doesn't linger unregistered.</param>
    /// <param name="enable">False to file the mod but leave it switched off (a test-harness save: the harness never
    /// changes the player's collection for good).</param>
    internal Result Register(string root, string dirName, string modName, string? folder, Action? rollback = null,
                             bool enable = true)
    {
        if (ownedByAutoRefit) compositor.ExpectOwnRefitWrite(dirName);
        var ec = penumbra.AddModDirectory(dirName);
        if (ec != PenumbraApiEc.Success)
        {
            log.Warning("[Proteus] AddMod({0}) -> {1}", dirName, ec);
            rollback?.Invoke();
            return new(false, "", "", string.Format(ProteusLoc.Localize("Service.RegisterFailed.Fmt",
                "Wrote the mod, but Penumbra couldn't register it ({0}). Rescan mods in Penumbra."), ec));
        }

        // Queued, not replacing: the Studio's one instance also registers accessories, and a refit made while one is
        // still being switched on must not strand it.
        queue.Enqueue(new Pending(dirName, modName, 0, ListPath(folder, modName), enable));
        if (queue.Count > 1) log.Information("[Proteus] mod {0} queued behind {1} other(s) to be switched on", dirName, queue.Count - 1);
        return new(true, root, dirName, "", Made: true);
    }

    /// <summary>
    /// The manifest and nothing else.
    /// <para/>
    /// It has to be written before any group goes in: <see cref="PenumbraModMeta"/> reads a folder without one as
    /// pre-v4 and refuses to write into it. Pure filesystem, so it is testable without the game.
    /// </summary>
    internal static void WriteScaffold(string root, string modName, string description)
        => PenumbraModMeta.AtomicWrite(Path.Combine(root, PenumbraModMeta.MetaFile),
                                       PenumbraModMeta.NewMetaJson(modName, "Proteus", description));

    /// <summary>
    /// Continue a registration across frames: enable the mod in the player's collection and say so once it takes.
    /// Null while Penumbra is still loading it. Harmless to call with nothing pending.
    /// </summary>
    internal string? Pump()
    {
        long now = Environment.TickCount64;
        if (queue.Head(now, ActivateTimeoutMs, out bool reachedHead) is not { } p) return null;
        if (reachedHead) nextAttempt = 0;
        if (now < nextAttempt) return null;
        nextAttempt = now + AttemptIntervalMs;

        // Filed first, because Penumbra cannot file a mod it has not finished loading: ModMissing is "not yet". Any
        // other failure leaves the mod at the top level, which is no reason not to switch it on.
        if (p.ListPath is { } path)
        {
            var moved = penumbra.SetModListPath(p.DirName, path);
            if (moved == PenumbraApiEc.ModMissing && now < p.Deadline) return null;
            if (moved != PenumbraApiEc.Success)
                log.Warning("[Proteus] refit mod {0}: couldn't file it under {1} ({2})", p.DirName, path, moved);
            queue.ReplaceHead(p = p with { ListPath = null });
        }

        if (!p.Enable)
        {
            LastFinished = p.DirName;
            queue.Dequeue();
            nextAttempt = 0;
            log.Information("[Proteus] mod {0} filed and left switched off", p.DirName);
            return string.Format(ProteusLoc.Localize("Refit.Mod.LeftOff.Fmt",
                "Made \"{0}\" and left it switched off."), p.ModName);
        }

        var collId = penumbra.GetPlayerCollectionId();
        if (collId == null)
        {
            // Not a reason to wait: no collection is a standing state, not a loading one.
            log.Warning("[Proteus] refit mod {0}: no player collection — enable it manually", p.DirName);
            return Done(p, enabled: false);
        }

        // Ask, then read back: a discarded write still reports Success.
        if (ownedByAutoRefit) compositor.ExpectOwnRefitWrite(p.DirName);
        penumbra.SetModEnabled(collId.Value, p.DirName, true);
        if (penumbra.GetModSettings(collId.Value, p.DirName) is { Enabled: true }) return Done(p, enabled: true);

        if (now < p.Deadline) return null;   // still settling — ask again shortly

        log.Warning("[Proteus] refit mod {0}: Penumbra would not report it enabled within {1}ms",
            p.DirName, ActivateTimeoutMs);
        return Done(p, enabled: false);
    }

    private string Done(Pending p, bool enabled)
    {
        LastFinished = p.DirName;
        queue.Dequeue();
        nextAttempt = 0;
        if (enabled) compositor.TriggerRecomposite("refit-mod-created", deferWhileHeld: ownedByAutoRefit);
        log.Information("[Proteus] refit mod {0} enabled={1}", p.DirName, enabled);
        return enabled
            ? string.Format(ProteusLoc.Localize("Refit.Mod.Enabled.Fmt", "Made \"{0}\" and switched it on."), p.ModName)
            : string.Format(ProteusLoc.Localize("Refit.Mod.NotEnabled.Fmt",
                "Made \"{0}\", but couldn't switch it on — enable it in Penumbra."), p.ModName);
    }

    /// <summary>Whether Proteus made the mod at <paramref name="root"/> — its manifest names Proteus as the author, as
    /// <see cref="WriteScaffold"/> writes it. False when the manifest cannot be read.</summary>
    internal static bool IsMadeByProteus(string root)
    {
        try
        {
            if (!PenumbraModMeta.HasReadableManifest(root)) return false;
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile)));
            return doc.RootElement.TryGetProperty("Author", out var author)
                   && author.ValueKind == System.Text.Json.JsonValueKind.String
                   && string.Equals(author.GetString(), "Proteus", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Unreadable reads as somebody else's: the refit then treats it as any mod.
            return false;
        }
    }

    /// <summary>The mod's own name out of its manifest, or null when there is nothing readable there.</summary>
    private static string? NameOf(string root)
    {
        try
        {
            if (!PenumbraModMeta.HasReadableManifest(root)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile)));
            return doc.RootElement.TryGetProperty("Name", out var name) ? name.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>"Coat — Neolithe", then "Coat — Neolithe (2)": the first name is never numbered.</summary>
    private static string Numbered(string name, int n) => n <= 1 ? name : $"{name} ({n})";

    /// <summary>How many same-named items to allow before giving up rather than spinning.</summary>
    private const int MaxNames = 20;

    /// <summary>
    /// The folder in Penumbra's mod list the mods made here are filed under — refits and the game's gear edited —
    /// named in the player's language. Only where a new mod is filed, never how one is found, so a language change
    /// strands nothing; a '/' would nest it.
    /// </summary>
    internal static string OwnModsFolder
        => ProteusLoc.Localize("Refit.Mod.Folder", "Proteus Upscales").Replace('/', '-').Trim();

    /// <summary>The path Penumbra files a mod at: the folder, then the mod's name.</summary>
    internal static string? ListPath(string? folder, string modName)
        => string.IsNullOrWhiteSpace(folder) ? null : $"{folder}/{modName.Replace('/', '-')}";

    /// <param name="Deadline">When <see cref="Pump"/> gives up on it; 0 until it reaches the head of the queue.</param>
    /// <param name="ListPath">Where to file it in Penumbra's mod list; null once done, or never asked.</param>
    /// <param name="Enable">Switch it on once filed; false leaves it off.</param>
    internal record struct Pending(string DirName, string ModName, long Deadline, string? ListPath, bool Enable = true);

    /// <summary>
    /// Mods registered and waiting to be switched on, oldest first; <see cref="Pump"/> works on the head. Each entry's
    /// clock starts when it reaches the head, so one queued behind a slow mod still gets its whole window. Pure.
    /// </summary>
    internal sealed class PendingQueue
    {
        private readonly List<Pending> items = [];

        public int Count => items.Count;
        public void Enqueue(Pending p) => items.Add(p);
        public void Dequeue() { if (items.Count > 0) items.RemoveAt(0); }
        public void ReplaceHead(Pending p) { if (items.Count > 0) items[0] = p; }

        /// <summary>The head, its deadline stamped <paramref name="now"/> + <paramref name="timeoutMs"/> the first time
        /// it is asked for (<paramref name="reachedHead"/> true then); null when empty.</summary>
        public Pending? Head(long now, long timeoutMs, out bool reachedHead)
        {
            reachedHead = false;
            if (items.Count == 0) return null;
            if (items[0].Deadline == 0)
            {
                items[0] = items[0] with { Deadline = now + timeoutMs };
                reachedHead = true;
            }
            return items[0];
        }

        public bool Contains(string dirName)
            => items.Exists(p => string.Equals(p.DirName, dirName, StringComparison.OrdinalIgnoreCase));
    }

    private readonly PendingQueue queue = new();
    private long nextAttempt;

    /// <summary>The folder of the mod <see cref="Pump"/> last finished (filed, switched on or given up on).</summary>
    internal string? LastFinished { get; private set; }

    /// <summary>The mod in folder <paramref name="dirName"/> is still being registered and switched on.</summary>
    internal bool IsPendingFor(string dirName) => queue.Contains(dirName);

    /// <summary>How often to re-ask while waiting, so Penumbra IPC is not called every frame.</summary>
    private const long AttemptIntervalMs = 250;

    /// <summary>How long to keep asking before giving up and saying so.</summary>
    private const long ActivateTimeoutMs = 15_000;
}
