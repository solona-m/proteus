using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using Proteus.Services;

namespace Proteus.Interop;

/// <summary>
/// The live game behind <see cref="GameScreenshot"/>. The HUD is switched through the game's own
/// <c>RaptureAtkModule.IsUiVisible</c> (its setter calls the game's <c>SetUiVisibility</c>, what the player's own HUD key
/// does), on the framework thread only.
/// </summary>
internal sealed class ScreenshotGame(
    IFramework framework, IUiBuilder ui, IClientState clientState, IObjectTable objects, ICondition condition,
    ITextureProvider textures, ITextureReadbackProvider readback) : IScreenshotGame
{
    /// <summary>When no picture is taken: loading and logging out (a character list may follow), and cutscenes, whose
    /// subtitles can hold the character's name.</summary>
    internal static readonly ConditionFlag[] NoPicture =
    [
        ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.LoggingOut,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
    ];

    public bool OnFrameworkThread => framework.IsInFrameworkUpdateThread;

    public Task<T> Run<T>(Func<T> f) => framework.RunOnFrameworkThread(f);

    public Task<T> NextUpdate<T>(Func<T> f) => framework.RunOnTick(f, delayTicks: 1);

    public string? NotNow()
    {
        if (!clientState.IsLoggedIn || objects.LocalPlayer == null) return "no character was logged in";
        foreach (var flag in NoPicture)
            if (condition[flag]) return "a loading screen, a cutscene or a logout was under way";
        // Minimised, the game may go on without drawing, and the frame taken could be an old one.
        return IsIconic(ui.WindowHandlePtr) ? "the game was minimised" : null;
    }

    /// <summary>Visible when the game can't say, which means no picture.</summary>
    public unsafe bool HudVisible
    {
        get
        {
            var atk = RaptureAtkModule.Instance();
            return atk == null || atk->IsUiVisible;
        }
        set
        {
            var atk = RaptureAtkModule.Instance();
            if (atk != null) atk->IsUiVisible = value;
        }
    }

    /// <summary>Dalamud starts an ImGui frame for each frame the game presents, its windows hidden or not
    /// (<c>IUiBuilder.FrameCount</c> would stop with our own drawing).</summary>
    public int DrawnFrames => ImGui.GetFrameCount();

    public async Task<ICapturedFrame> Take(CancellationToken ct)
    {
        var viewport = await Run(() => ImGui.GetMainViewport().ID).ConfigureAwait(false);
        return await ViewportCapture.Take(textures, readback, viewport, includeUi: false, ct).ConfigureAwait(false);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);
}
