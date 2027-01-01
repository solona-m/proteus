using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Proteus.Services.HairFlow;

namespace Proteus.Gui;

/// <summary>How strand directions are shown: as colour, and as lines spread evenly over the screen.</summary>
internal static class HairFlowOverlay
{
    /// <summary>The most lines drawn on the character.</summary>
    internal const int MaxLines = 2000;

    /// <summary>One line to a square of this many pixels.</summary>
    internal const float Cell = 14f;

    /// <summary>A line's length, in pixels.</summary>
    internal const float LineLength = 11f;

    /// <summary>A direction as the model file stores it, read as a colour: what other tools show as "vertex colour 3".</summary>
    internal static (byte R, byte G, byte B) Colour(Vector3 direction)
    {
        var stored = HairFlowWriter.Encode(direction);
        return (stored[0], stored[1], stored[2]);
    }

    /// <summary>The line's two ends about <paramref name="at"/>. Directions are kept tip to root, so the root is ahead.</summary>
    internal static (Vector3 Root, Vector3 Tip) Ends(Vector3 at, Vector3 direction, float length)
        => (at + direction * (length * 0.5f), at - direction * (length * 0.5f));

    /// <summary>A line on screen at <paramref name="centre"/>, always <see cref="LineLength"/> long unless it points at the
    /// eye; null when it shows no direction at all.</summary>
    /// <param name="root">Where a point a little toward the root lands on screen.</param>
    internal static (Vector2 Root, Vector2 Tip)? OnScreen(Vector2 centre, Vector2 root, Vector2 tip)
    {
        var way = root - tip;
        float length = way.Length();
        if (!(length > 1e-3f) || !float.IsFinite(length)) return null;
        var half = way * (LineLength * 0.5f / length);
        return (centre + half, centre - half);
    }

    /// <summary>Draw one direction: a line in its own colour over a dark edge, with a dot at the root.</summary>
    internal static void Draw(ImDrawListPtr dl, Vector2 centre, Vector2 root, Vector2 tip, Vector3 direction)
    {
        if (OnScreen(centre, root, tip) is not { } line) return;
        var (r, g, b) = Colour(direction);
        uint colour = 0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | r;
        dl.AddLine(line.Root, line.Tip, 0xA0000000u, 3f);
        dl.AddLine(line.Root, line.Tip, colour, 1.5f);
        dl.AddCircleFilled(line.Root, 2f, colour, 8);
    }

    /// <summary>One candidate to a screen cell: the nearest to the eye.</summary>
    internal sealed class Picker
    {
        private readonly Dictionary<(int, int), (float Depth, int Item)> cells = [];

        public void Clear() => cells.Clear();

        public void Offer(Vector2 screen, float depth, int item)
        {
            if (!float.IsFinite(screen.X) || !float.IsFinite(screen.Y) || !float.IsFinite(depth)) return;
            var cell = ((int)MathF.Floor(screen.X / Cell), (int)MathF.Floor(screen.Y / Cell));
            if (cells.TryGetValue(cell, out var held) ? depth >= held.Depth : cells.Count >= MaxLines) return;
            cells[cell] = (depth, item);
        }

        public IEnumerable<int> Picked
        {
            get { foreach (var (_, item) in cells.Values) yield return item; }
        }
    }
}
