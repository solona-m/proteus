#if PROTEUS_TEST_HARNESS
using System.Linq;
using Proteus.TestHarness;

namespace Proteus.Gui;

/// <summary>
/// "Save the selected parts to an accessory mod" as the test harness drives it (harness builds only, ADR 0002): the
/// panel's own button path on the session's model. The mod it makes is new and is kept, like install-mod's.
/// </summary>
public sealed partial class PartsPanel
{
    StudioAccessoryStart IStudioHarness.StartAccessory(StudioAccessoryRequest request, StudioSession session)
    {
        static StudioAccessoryStart Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), 0);
        HarnessSync();
        if (parts is not { } model || HarnessRoot(session.ModDir) is not { } root)
            return Refuse(409, "studio-changed", "no model is open");
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");

        // Everything checked before anything changes.
        foreach (var label in request.Parts)
            if (!model.Parts.Any(p => p.Label == label))
                return Refuse(404, "unknown-part", $"no part {label} in the open model");
        var skin = request.Parts.Count(l => model.Parts.Any(p => p.Label == l && Services.Matcap.MatcapPlan.IsSkin(p)));
        var block = GateFor(request.Parts.Count, request.Parts.Count - skin, TargetIsContent, AccessoryGearModel,
                            AccessoryEditUnsaved, accessoryJob != null,
                            copyAwaitingEnable != null && string.Equals(copyAwaitingEnable, modDir, System.StringComparison.OrdinalIgnoreCase));
        if (HarnessCode(block) is { } refusal) return Refuse(refusal.Status, refusal.Code, AccessoryReason(block));

        if (tool != Tool.Navigate) SwitchTool(Tool.Navigate);
        ticked.Clear();
        foreach (var label in request.Parts) ticked.Add(label);
        toggleName = request.Name ?? string.Empty;
        // Filed but left off: the harness never switches a mod on for good (ADR 0002); QA holds it on with mod-settings.
        if (StartAccessorySave(enable: false) is { } failed)
            return Refuse(409, failed.Code, failed.Message);
        return new StudioAccessoryStart(null, accessoryRun);
    }

    /// <summary>The harness's answer for a disabled button; null when it is enabled.</summary>
    internal static (int Status, string Code)? HarnessCode(AccessoryBlock block) => block switch
    {
        AccessoryBlock.None          => null,
        AccessoryBlock.Busy          => (409, "studio-busy"),
        AccessoryBlock.EditPending   => (409, "studio-busy"),
        AccessoryBlock.ImportedPiece => (409, "imported-piece"),
        AccessoryBlock.NotGear       => (409, "not-gear"),
        AccessoryBlock.NeedParts     => (400, "invalid-field"),
        AccessoryBlock.OnlySkin      => (409, "only-skin"),
        _                            => (409, "studio-busy"),
    };

    StudioAccessoryStatus? IStudioHarness.AccessoryStatus(int run)
    {
        if (run != accessoryRun || run == 0) return null;
        if (accessoryJob != null || accessoryLast is not { } last || last.Run != run)
            return new StudioAccessoryStatus(run, true, null);
        var w = last.Written;
        string code = w.Code, message = w.Message;
        bool registered = w.Ok && last.RegisterError == null;
        if (w.Ok && last.RegisterError != null)
        {
            code = last.RegisterError == "cancelled" ? "cancelled" : "register-failed";
            message = last.RegisterError;
        }
        return new StudioAccessoryStatus(run, false, new StudioAccessoryResult(
            code, message, w.DirName, w.ModName,
            [.. w.Files.OrderBy(f => f.Key, System.StringComparer.OrdinalIgnoreCase).Select(f => new StudioFile(f.Key, f.Value))],
            w.Races, last.SkinLeftOut, w.TexturesFromGame, w.TexturesMissing.Count, w.Skeletons, w.ExtraBoneWithoutSkeleton,
            registered, last.Parts,
            [.. w.Materials.Select(m => new StudioAccessoryMaterial(m.Name, m.File, m.From == Services.PartsAccessory.PartsAccessoryPlan.From.Mod ? "mod" : "game"))],
            w.OwnedTextures, w.Ok ? AccessoryResultLine(w, last.SkinLeftOut) : null));
    }
}
#endif
