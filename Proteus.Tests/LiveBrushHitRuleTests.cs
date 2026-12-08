using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Gui;
using XivLiveMesh;
using Xunit;
using Rule = Proteus.Gui.LiveBrush.TargetRule;

namespace Proteus.Tests;

/// <summary>
/// The target's hit rules as the Studio's brush, part click and Move pick use them (plan pick-hidden-parts, AC-12): each
/// rule names the layer it hits on one stack of triangles along a ray, so the refactor that shares them with the
/// harness's pick probe is pinned to today's behaviour.
/// </summary>
public class LiveBrushHitRuleTests
{
    // Nearest first along the ray: H hidden cloth, L locked cloth, S skin, P cloth on a polygon a click cannot take, C cloth.
    private const int H = 0, L = 1, S = 2, P = 3, C = 4;
    private static readonly Vector3 From = new(0.3f, 0.3f, 10f), Down = new(0, 0, -1);

    /// <summary>The stack, without the layers <paramref name="removed"/>; triangle t is still layer t.</summary>
    private static (Vector3[] Posed, int[] Triangles) Stack(params int[] removed)
    {
        var posed = new List<Vector3>();
        var tris = new List<int>();
        for (int layer = 0; layer < 5; layer++)
        {
            float z = 5 - layer;
            // A removed layer is moved off the ray, so the indices stay put.
            float x = removed.Contains(layer) ? 50f : 0f;
            int b = posed.Count;
            posed.Add(new Vector3(x, 0, z));
            posed.Add(new Vector3(x + 1, 0, z));
            posed.Add(new Vector3(x, 1, z));
            tris.AddRange([b, b + 1, b + 2]);
        }
        return (posed.ToArray(), tris.ToArray());
    }

    private static readonly bool[] SkinFlags = [false, false, true, false, false];
    private static readonly bool[] HFlagged = [true, false, false, false, false];

    /// <summary>The hit's layer under <paramref name="rule"/>; skin blocks only while "Move skin too" is off.</summary>
    private static int? Hit(Rule rule, bool hFlagged = true, bool skinMoves = false, params int[] removed)
    {
        var (posed, tris) = Stack(removed);
        return LiveBrush.TargetRuleHit(rule, posed, tris, From, Down, hFlagged ? HFlagged : [],
                                       locked: t => t == L,
                                       skinBlocks: t => SkinFlags[t] && !skinMoves,
                                       skinStops: skinMoves ? [] : SkinFlags,
                                       polygonPickable: t => t != P)?.Triangle;
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-12")]
    public void Target_rule_hit_names_the_winning_layer()
    {
        // Past locked parts: L does not block, S is next and skin is no hit; without S, P (pickability is not this rule's).
        Assert.Null(Hit(Rule.BrushPastLocked));
        Assert.Equal(P, Hit(Rule.BrushPastLocked, removed: S));
        Assert.Equal(S, Hit(Rule.BrushPastLocked, skinMoves: true, removed: L));

        // Skin stops: L is cloth like any other here; skin first is no hit, unless skin moves.
        Assert.Equal(L, Hit(Rule.BrushSkinStop));
        Assert.Null(Hit(Rule.BrushSkinStop, removed: [H, L]));
        Assert.Equal(S, Hit(Rule.BrushSkinStop, skinMoves: true, removed: [H, L]));

        // Polygons: the first drawn, pickable, non-skin layer (the panel's filter is what leaves locked parts out).
        Assert.Equal(L, Hit(Rule.MovePolygon));
        Assert.Equal(C, Hit(Rule.MovePolygon, removed: L));

        // Choosing a part: as past-locked.
        Assert.Null(Hit(Rule.MovePart));
        Assert.Equal(P, Hit(Rule.MovePart, removed: S));

        // Not hidden in game, H is first and every rule takes it.
        foreach (var rule in Enum.GetValues<Rule>()) Assert.Equal(H, Hit(rule, hFlagged: false));
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-12")]
    public void Rule_for_matches_todays_branches()
    {
        Assert.Equal(Rule.MovePolygon, LiveBrush.RuleFor(moveTools: true, polygonPick: true, hideLocked: false));
        // A polygon click handler without a filter falls back to choosing a part, as UpdateMove did.
        Assert.Equal(Rule.MovePart, LiveBrush.RuleFor(moveTools: true, polygonPick: false, hideLocked: false));
        Assert.Equal(Rule.MovePart, LiveBrush.RuleFor(moveTools: true, polygonPick: false, hideLocked: true));
        Assert.Equal(Rule.BrushPastLocked, LiveBrush.RuleFor(moveTools: false, polygonPick: false, hideLocked: true));
        Assert.Equal(Rule.BrushSkinStop, LiveBrush.RuleFor(moveTools: false, polygonPick: false, hideLocked: false));
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-7")]
    public void Nearest_pick_matches_UpdatePick()
    {
        static LiveMeshHit At(float d) => new(0, 0, 0, d, default, default);
        Assert.Equal(1, LiveBrush.NearestPick([At(3), At(1), At(2)]));
        Assert.Equal(0, LiveBrush.NearestPick([At(1), At(1)]));            // a tie goes to the first
        Assert.Equal(2, LiveBrush.NearestPick([null, At(5), At(4)]));
        Assert.Equal(-1, LiveBrush.NearestPick([null, null]));
        Assert.Equal(-1, LiveBrush.NearestPick([]));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-35")]
    public void Failed_screen_ray_reads_overUi_and_hits_nothing()
    {
        bool cast = false;
        var hit = LiveBrush.MouseRayHit(() => true, () => null, (_, _) => { cast = true; return null; }, out bool overUi);
        Assert.Null(hit);
        Assert.True(overUi);
        Assert.False(cast);

        var (posed, tris) = Stack();
        var through = LiveBrush.MouseRayHit(() => false, () => (From, Down),
                                            (o, d) => LiveBrush.SeeThroughRaycast(posed, tris, o, d, [], null, null), out overUi);
        Assert.False(overUi);
        Assert.Equal(H, through?.Triangle);
    }
}
