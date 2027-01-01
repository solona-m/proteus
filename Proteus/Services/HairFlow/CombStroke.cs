using System;
using System.Collections.Generic;
using System.Numerics;

namespace Proteus.Services.HairFlow;

/// <summary>
/// Turns the mouse's way over the hair into dabs of the comb: where, and which way the strand runs there.
/// <para/>
/// The direction is measured on screen, as the last stretch of the mouse's way, and carried into the model through the pose at
/// the hit of the moment: a drag down a lock crosses bones, and a point remembered in the model would have been unposed by
/// another one. Dabs are laid by distance, so a still mouse combs nothing and the frame rate changes nothing.
/// </summary>
internal sealed class CombStroke
{
    /// <param name="At">The brush's centre, in the model's space.</param>
    /// <param name="Drag">The way the mouse went there, in the same space. Not unit length.</param>
    internal readonly record struct Dab(Vector3 At, Vector3 Drag);

    /// <summary>The gap between dabs, against the brush's radius.</summary>
    private const float Spacing = 0.15f;

    /// <summary>Most dabs in one frame; a faster drag spreads them wider.</summary>
    internal const int MaxPerFrame = 16;

    /// <summary>How far behind the mouse its direction is measured from, in pixels: long enough to hide a hand's jitter.</summary>
    private const float Trail = 8f;

    /// <summary>A way shorter than this, in pixels, has no direction yet.</summary>
    private const float MinTrail = 4f;

    private Vector2 behind, lastPixel;
    private Vector3? last;

    /// <summary>The stroke is over, or the mouse left the hair: the next point starts afresh.</summary>
    public void Stop() => last = null;

    /// <summary>The dabs for the mouse now being at <paramref name="pixel"/>.</summary>
    /// <param name="cursor">What it is over, in the model's space; null off the hair.</param>
    /// <param name="toViewer">From there to the eye, in the same space.</param>
    /// <param name="rayAtHit">A pixel's ray in the model's space, through the pose at that hit; null where it can't be had.</param>
    /// <param name="combing">False while the brush does something else: the way made meanwhile never counts.</param>
    public List<Dab> Move(Vector2 pixel, Vector3? cursor, Vector3 toViewer,
                          Func<Vector2, (Vector3 Origin, Vector3 Dir)?> rayAtHit, float radius, bool combing)
    {
        var dabs = new List<Dab>();
        if (cursor is not { } at || !combing) { Stop(); return dabs; }
        if (last is not { } from)
        {
            last = at;
            behind = lastPixel = pixel;
            return dabs;
        }

        var way = at - from;
        float gap = radius * Spacing, length = way.Length();
        if (!(length >= gap) || !(gap > 0f)) return dabs;

        // From one card to another behind it: nothing was combed on the way.
        bool jumped = MathF.Abs(Vector3.Dot(way, toViewer)) > radius;
        int count = jumped ? 1 : (int)MathF.Min(length / gap, MaxPerFrame);
        float step = jumped ? 1f : MathF.Max(gap, length / (MaxPerFrame + 1)) / length;
        var start = lastPixel;
        for (int i = 1; i <= count; i++)
        {
            lastPixel = Vector2.Lerp(start, pixel, step * i);
            last = from + way * (step * i);
            float trail = Vector2.Distance(lastPixel, behind);
            if (trail > Trail) behind = lastPixel + (behind - lastPixel) * (Trail / trail);
            if (trail < MinTrail) continue;
            if (OnPlane(rayAtHit(behind), at, toViewer) is { } a && OnPlane(rayAtHit(lastPixel), at, toViewer) is { } b && a != b)
                dabs.Add(new Dab(last.Value, b - a));
        }
        return dabs;
    }

    private static Vector3? OnPlane((Vector3 Origin, Vector3 Dir)? ray, Vector3 point, Vector3 normal)
    {
        if (ray is not { } r) return null;
        float into = Vector3.Dot(r.Dir, normal);
        if (!(MathF.Abs(into) > 1e-6f * r.Dir.Length())) return null;
        var hit = r.Origin + r.Dir * (Vector3.Dot(point - r.Origin, normal) / into);
        return float.IsFinite(hit.X + hit.Y + hit.Z) ? hit : null;
    }
}
