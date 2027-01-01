using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services.HairFlow;

namespace Proteus.Gui;

/// <summary>What the Hair flow tool does and says, decided without any UI so it can be tested; the panel carries it out.</summary>
internal static class HairFlowPolicy
{
    internal enum Stroke { Comb, Smooth }

    /// <summary>A line under the tool's settings.</summary>
    internal enum Note
    {
        /// <summary>Nothing of the model is drawn with the hair shader.</summary>
        NoHair,
        /// <summary>It is hair, but no part of it can store directions.</summary>
        NoRoom,
        SomePartsNotHair,
        SomePartsNoRoom,
        /// <summary>A part stores none yet; combing it adds them.</summary>
        AddsDirections,
    }

    /// <summary>What a change must bring up to date in the view in use. The lines on the character are read live.</summary>
    internal readonly record struct Refresh(bool ModelView, bool InPlacePreview);

    /// <summary>The most one dab of the comb turns the middle of the brush: a pass over a lock is about a dozen dabs.</summary>
    private const float MaxDab = 0.4f;

    internal static Stroke StrokeFor(bool ctrl) => ctrl ? Stroke.Smooth : Stroke.Comb;

    /// <summary>The Strength slider as what one dab does.</summary>
    internal static float DabRate(float strengthPercent) => Math.Clamp(strengthPercent / 100f, 0f, 1f) * MaxDab;

    /// <param name="withDirections">The meshes whose file stores directions.</param>
    internal static List<Note> Notes(IReadOnlyDictionary<int, HairFlowMeshes.Answer> answers, IReadOnlySet<int> withDirections)
    {
        bool Any(params HairFlowMeshes.Answer[] of) => answers.Values.Any(of.Contains);
        bool full = Any(HairFlowMeshes.Answer.NoRoom, HairFlowMeshes.Answer.UnwritableType);
        if (!Any(HairFlowMeshes.Answer.Combable)) return [full ? Note.NoRoom : Note.NoHair];

        var notes = new List<Note>();
        if (Any(HairFlowMeshes.Answer.NotHair)) notes.Add(Note.SomePartsNotHair);
        if (full) notes.Add(Note.SomePartsNoRoom);
        if (answers.Any(a => a.Value == HairFlowMeshes.Answer.Combable && !withDirections.Contains(a.Key))) notes.Add(Note.AddsDirections);
        return notes;
    }

    internal static Refresh AfterChange(bool modelView) => new(ModelView: modelView, InPlacePreview: !modelView);
}
