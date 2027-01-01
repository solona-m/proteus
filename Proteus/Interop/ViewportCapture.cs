using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Proteus.Services;

namespace Proteus.Interop;

/// <summary>
/// The game screen, taken on the GPU and read back to memory: Copy Logs' screenshot (<see cref="GameScreenshot"/>) and
/// the test harness's both use it. Taking the frame and reading it are two steps, so the HUD need only be hidden for the
/// first.
/// </summary>
internal static class ViewportCapture
{
    /// <summary>Take the next drawn frame of a viewport.</summary>
    /// <param name="includeUi">False takes it before Dalamud draws anything, so no plugin window is in it.</param>
    public static async Task<ICapturedFrame> Take(ITextureProvider textures, ITextureReadbackProvider readback, uint viewportId,
                                                  bool includeUi, CancellationToken ct)
        => new Frame(await textures.CreateFromImGuiViewportAsync(
            new ImGuiViewportTextureArgs { ViewportId = viewportId, TakeBeforeImGuiRender = !includeUi, KeepTransparency = false },
            "proteus-capture", ct).ConfigureAwait(false), readback);

    private sealed class Frame(IDalamudTextureWrap wrap, ITextureReadbackProvider readback) : ICapturedFrame
    {
        public async Task<RawFrame> Read(int? maxSide, CancellationToken ct)
        {
            var args = new TextureModificationArgs { DxgiFormat = FramePng.B8G8R8A8Unorm };
            if (maxSide is { } max)
            {
                // The GPU scales it while converting.
                var (w, h) = GameScreenshot.Fit(wrap.Width, wrap.Height, max);
                args.NewWidth = w;
                args.NewHeight = h;
            }
            var (spec, data) = await readback.GetRawImageAsync(wrap, args, leaveWrapOpen: true, ct).ConfigureAwait(false);
            return new RawFrame(spec.Width, spec.Height, spec.Pitch, spec.DxgiFormat, data);
        }

        public void Dispose() => wrap.Dispose();
    }
}
