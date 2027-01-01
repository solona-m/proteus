using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.Matcap;
using Proteus.Services.PartsAccessory;

namespace Proteus.Gui;

/// <summary>
/// "Save the selected parts to an accessory mod": instead of hiding the ticked parts behind a switch, copy them into a
/// new slotless accessory — a Proteus content pack drawn on an invisible carrier whatever the character wears. The
/// source mod, or the game's own gear, is never written; nothing is flushed. The writing runs off the frame
/// (<see cref="PartsAccessoryWriter"/>), the registration back on it (<see cref="RefitModService.Register"/>).
/// </summary>
public sealed partial class PartsPanel
{
    /// <summary>Why the button is off, first that applies; <see cref="AccessoryBlock.None"/> when it is on.</summary>
    internal enum AccessoryBlock { None, Busy, EditPending, ImportedPiece, NotGear, NeedParts, OnlySkin }

    /// <summary>The save running off the frame, or null.</summary>
    private Task? accessoryJob;

    /// <summary>The panel was torn down while a save ran: its output is rolled back unregistered.</summary>
    private volatile bool accessoryCancelled;

    /// <summary>Why the last save failed, drawn under the button.</summary>
    private string? accessoryError;

    /// <summary>The last finished save, for the harness: the writer's result and, once registered, the registration.</summary>
    // A property: only harness builds read it back.
    private (int Run, PartsAccessoryWriter.Result Written, string? RegisterError, IReadOnlyList<string> SkinLeftOut,
             IReadOnlyList<string> Parts)? accessoryLast { get; set; }

    /// <summary>A finished save's result line, by mod folder, until <see cref="RefitModService.Pump"/> files that mod.</summary>
    private readonly Dictionary<string, string> accessoryLines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The status after <see cref="RefitModService.Pump"/> finished a mod: an accessory's result line above
    /// Pump's own line, so the races, cautions and skin left out stay on screen.</summary>
    private string PumpStatus(string pumped)
        => refitMods.LastFinished is { } dir && accessoryLines.Remove(dir, out var line) ? line + "\n" + pumped : pumped;

    /// <summary>Counts the saves started, so the harness can tell its own save's result from an earlier one.</summary>
    private int accessoryRun;

    /// <summary>The order the reasons are checked in is the order they are worth hearing.</summary>
    internal static AccessoryBlock GateFor(int ticked, int tickedNonSkin, bool importedPiece, bool gearModel,
                                           bool editUnsaved, bool saving, bool copyRegistering)
    {
        if (saving || copyRegistering) return AccessoryBlock.Busy;
        if (editUnsaved) return AccessoryBlock.EditPending;
        if (importedPiece) return AccessoryBlock.ImportedPiece;
        if (!gearModel) return AccessoryBlock.NotGear;
        if (ticked == 0) return AccessoryBlock.NeedParts;
        if (tickedNonSkin == 0) return AccessoryBlock.OnlySkin;
        return AccessoryBlock.None;
    }

    /// <summary>The tooltip for a block.</summary>
    internal static string AccessoryReason(AccessoryBlock block)
    {
        var ps = Strings.Parts;
        return block switch
        {
            AccessoryBlock.Busy          => ps.AccessoryBusy,
            AccessoryBlock.EditPending   => ps.AccessoryEditPending,
            AccessoryBlock.ImportedPiece => ps.AccessoryImportedPiece,
            AccessoryBlock.NotGear       => ps.AccessoryNotGear,
            AccessoryBlock.NeedParts     => ps.AccessoryNeedParts,
            AccessoryBlock.OnlySkin      => ps.AccessoryOnlySkin,
            _                            => ps.AccessoryTip,
        };
    }

    /// <summary>A Studio edit not on disk yet — a brush save owed, or a stroke, move or grab still open. Wider than the
    /// harness's own check only in name: the save is cut from the file on disk, so anything not there would be lost.</summary>
    private bool AccessoryEditUnsaved
        => brushChangedAt >= 0 || volume is { Moving: true } or { Grabbing: true } or { StrokeOpen: true };

    /// <summary>The ticked parts the accessory keeps: every ticked part of this model that is not body skin.</summary>
    private List<string> AccessoryKept()
        => parts == null ? [] : [.. parts.Parts.Where(p => ticked.Contains(p.Label) && !MatcapPlan.IsSkin(p))
                                                .Select(p => p.Label).Distinct(StringComparer.Ordinal)];

    /// <summary>The ticked parts left out for being body skin.</summary>
    private List<string> AccessorySkinLeftOut()
        => parts == null ? [] : [.. parts.Parts.Where(p => ticked.Contains(p.Label) && MatcapPlan.IsSkin(p))
                                                .Select(p => p.Label).Distinct(StringComparer.Ordinal)];

    /// <summary>The open model is equipment or an accessory (not hair, a face, a tail or ears).</summary>
    private bool AccessoryGearModel
        => vanilla != null
        || (modelIndex >= 0 && modelIndex < models.Count
            && MatcapPlan.TargetOf(models[modelIndex].GamePath, out _) is { Kind: MatcapPlan.Kind.Gear });

    private AccessoryBlock CurrentAccessoryBlock()
        => GateFor(ticked.Count, AccessoryKept().Count, TargetIsContent, AccessoryGearModel, AccessoryEditUnsaved,
                   accessoryJob != null || shineJob != null,
                   copyAwaitingEnable != null && string.Equals(copyAwaitingEnable, modDir, StringComparison.OrdinalIgnoreCase));

    /// <summary>The button, under "Make a switch from the ticked parts".</summary>
    private void DrawAccessorySave()
    {
        var ps = Strings.Parts;
        var block = CurrentAccessoryBlock();
        using (ImRaii.Disabled(block != AccessoryBlock.None))
            if (ImGui.Button(ps.AccessoryBtn, FullWidth())) StartAccessorySave();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(AccessoryReason(block));

        if (accessoryJob != null) ImGui.TextDisabled(ps.AccessorySaving);
        if (accessoryError != null)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ProteusStyle.Bad, accessoryError);
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>
    /// Start a save. Framework thread. Null when it started; otherwise the refusal (also shown under the button), with
    /// its harness code.
    /// </summary>
    /// <param name="enable">Switch the new mod on once Penumbra has it; false (the test harness) files it and leaves
    /// it off.</param>
    private (string Code, string Message)? StartAccessorySave(bool enable = true)
    {
        var block = CurrentAccessoryBlock();
        if (block != AccessoryBlock.None)
            return (block.ToString(), AccessoryReason(block));

        string? modsRoot = penumbra.GetModDirectory();
        if (string.IsNullOrEmpty(modsRoot) || parts == null || modelIndex < 0 || modelIndex >= models.Count)
        {
            accessoryError = ProteusLoc.Localize("Parts.Accessory.Fail.NoModDir", "Penumbra's mod directory isn't available.");
            return (PartsAccessoryWriter.NoModDir, accessoryError);
        }

        // Captured here, as plain data: the worker never reads the panel.
        var row = models[modelIndex];
        var gamePaths = OpenModelGamePaths().OrderBy(p => SamePath(p, row.GamePath) ? 0 : 1)
                                            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        if (gamePaths.Count == 0) gamePaths.Add(row.GamePath);
        var kept = AccessoryKept().ToHashSet(StringComparer.Ordinal);
        var skinLeftOut = AccessorySkinLeftOut();
        var modelParts = parts;   // replaced, never changed in place, by the panel
        string subject = RefitSubject() ?? row.GamePath;
        string name = toggleName;
        int? wornVariant = WornVariant(gamePaths[0]);
        string key = ViewportKey;
        string? stagingRoot = null;
        try { stagingRoot = Plugin.PluginInterface?.ConfigDirectory.FullName; } catch (Exception) { /* no staging root: in-root */ }
        Func<string, byte[]?> readGame = path => textureLoader.LoadRawFile(null, path);

        byte[]? bytes = null;
        string? file = null, sourceRoot = null;
        Dictionary<string, List<string>>? selection = null;
        if (vanilla != null)
        {
            if (brushBase == null)
            {
                accessoryError = string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Unreadable.Fmt",
                    "The model could not be read: {0}"), row.GamePath);
                return (PartsAccessoryWriter.ModelUnreadable, accessoryError);
            }
            bytes = (byte[])brushBase.Clone();
        }
        else
        {
            sourceRoot = ModRoot();
            if (sourceRoot == null || !ModPath.TryResolve(sourceRoot, row.File, out var full))
            {
                accessoryError = string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Unreadable.Fmt",
                    "The model could not be read: {0}"), row.File);
                return (PartsAccessoryWriter.ModelUnreadable, accessoryError);
            }
            file = full;
            if (penumbra.GetPlayerCollectionId() is { } coll && modDir != null
                && penumbra.GetModSettings(coll, modDir) is { } settings)
                selection = settings.Options;
        }

        accessoryError = null;
        accessoryCancelled = false;
        int run = ++accessoryRun;
        var modRedirectPaths = redirects.Select(r => r.GamePath).ToList();
        accessoryJob = Task.Run(() =>
        {
            PartsAccessoryPlan.SourceMod? source = null;
            if (sourceRoot != null)
            {
                try { source = new PartsAccessoryPlan.SourceMod(sourceRoot, PenumbraPackage.ReadInstalledManifest(sourceRoot), selection); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    log.Warning("[Proteus] accessory: could not read {0}'s manifest ({1}); its own files are not used", sourceRoot, ex.Message);
                }
            }
            var (worn, folders) = PartsAccessoryWriter.FoldersFor(gamePaths[0], sourceRoot, modRedirectPaths, wornVariant, readGame);
            var result = PartsAccessoryWriter.Write(new PartsAccessoryWriter.Request(
                modsRoot, bytes, file, modelParts, kept, gamePaths, source, subject, name,
                ProteusLoc.Localize("Parts.Accessory.DefaultName", "Accessory"), worn, folders, stagingRoot,
                readGame, GameFileExists, message => log.Warning("[Proteus] accessory: {0}", message)));
            // Torn down while writing: rolled back here, as the framework may not run the finish any more.
            if (result.Ok && accessoryCancelled)
            {
                if (!PartsAccessoryWriter.RollBack(result))
                    log.Warning("[Proteus] accessory {0} was written but not registered, and could not be removed", result.DirName);
                return PartsAccessoryWriter.Result.Refuse("cancelled", "cancelled");
            }
            if (result.Ok)
            {
                try { compositor.PrewarmPackTextures(result.Root); }
                catch (Exception ex) { log.Warning("[Proteus] accessory: texture prewarm failed: {0}", ex.Message); }
            }
            return result;
        }).ContinueWith(t => Plugin.Framework.RunOnFrameworkThread(() => FinishAccessorySave(t, run, key, skinLeftOut, enable, [.. kept.OrderBy(l => l, StringComparer.Ordinal)])));
        return null;
    }

    private static bool SamePath(string a, string b)
        => string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Back on the framework thread: register the written mod, or say why not.</summary>
    private void FinishAccessorySave(Task<PartsAccessoryWriter.Result> job, int run, string key, IReadOnlyList<string> skinLeftOut,
                                     bool enable, IReadOnlyList<string> keptLabels)
    {
        accessoryJob = null;
        PartsAccessoryWriter.Result result;
        if (job.IsFaulted || job.IsCanceled)
        {
            var ex = job.Exception?.GetBaseException();
            log.Error(ex ?? new Exception("cancelled"), "[Proteus] accessory save failed");
            result = PartsAccessoryWriter.Result.Refuse(PartsAccessoryWriter.WriteFailed,
                string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Write.Fmt", "Failed to write the accessory: {0}"),
                              ex?.Message ?? "cancelled"));
        }
        else result = job.Result;

        if (accessoryCancelled)
        {
            // Torn down meanwhile: nothing is registered after teardown.
            if (result.Ok && !PartsAccessoryWriter.RollBack(result))
                log.Warning("[Proteus] accessory {0} was written but not registered, and could not be removed", result.DirName);
            accessoryLast = (run, result, "cancelled", skinLeftOut, keptLabels);
            return;
        }

        if (!result.Ok)
        {
            accessoryError = result.Message;
            accessoryLast = (run, result, null, skinLeftOut, keptLabels);
            log.Warning("[Proteus] accessory: {0} ({1})", result.Message, result.Code);
            return;
        }

        var made = refitMods.Register(result.Root, result.DirName, result.ModName, RefitModService.OwnModsFolder,
            () =>
            {
                if (!PartsAccessoryWriter.RollBack(result))
                    log.Warning("[Proteus] accessory {0}: Penumbra refused it and it could not be removed", result.DirName);
            }, enable);
        if (!made.Ok)
        {
            accessoryError = made.Message;
            accessoryLast = (run, result, made.Message, skinLeftOut, keptLabels);
            return;
        }

        accessoryLast = (run, result, null, skinLeftOut, keptLabels);
        status = AccessoryResultLine(result, skinLeftOut);
        statusIsError = false;
        // Pump's own "made … switched on" line replaces the status when it files the mod: kept to go above it then.
        accessoryLines[result.DirName] = status;
        log.Information("[Proteus] accessory {0} saved from {1} part(s)", result.DirName, keptLabels.Count);

        // Only for the model it was saved from: another opened meanwhile keeps its own ticks.
        if (string.Equals(ViewportKey, key, StringComparison.Ordinal))
        {
            ticked.Clear();
            toggleName = string.Empty;
            viewport.Recolour();
        }
    }

    /// <summary>The status line after a save.</summary>
    internal static string AccessoryResultLine(PartsAccessoryWriter.Result r, IReadOnlyList<string> skinLeftOut)
    {
        var lines = new List<string>
        {
            string.Format(ProteusLoc.Localize("Parts.Accessory.Saved.Fmt",
                "Saved as the accessory mod \"{0}\". It is drawn whatever you wear, once Penumbra has switched it on."), r.ModName),
        };
        if (r.Races.Count > 0)
            lines.Add(string.Format(ProteusLoc.Localize("Parts.Accessory.Races.Fmt", "Fits: {0}."),
                string.Join(", ", r.Races.Select(c => ushort.TryParse(c, out var n) ? HairPortSettingsPanel.RaceName(n) : c))));
        if (skinLeftOut.Count > 0)
            lines.Add(string.Format(ProteusLoc.Localize("Parts.Accessory.SkinLeftOut.Fmt",
                "Left out, being skin: {0}."), string.Join(", ", skinLeftOut)));
        if (r.TexturesMissing.Count > 0)
            lines.Add(string.Format(ProteusLoc.Localize("Parts.Accessory.TextureMissing.Fmt",
                "{0} texture(s) the material names were found nowhere and draw with a fallback."), r.TexturesMissing.Count));
        if (r.ExtraBoneWithoutSkeleton)
            lines.Add(ProteusLoc.Localize("Parts.Accessory.NoExtraSkeleton",
                "Some parts follow extra bones the accessory has no skeleton for; they may not move with you."));
        lines.Add(ProteusLoc.Localize("Parts.Accessory.NoDye", "Dye is not carried over."));
        lines.Add(ProteusLoc.Localize("Parts.Accessory.OriginalStillShows",
            "The original still shows these parts while it is worn; make a switch above to hide them there."));
        return string.Join("\n", lines);
    }
}
