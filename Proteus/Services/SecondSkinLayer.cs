using System;
using System.Collections.Generic;

namespace Proteus.Services;

/// <summary>One stacked shell of the second skin: its own copy of the geometry, material and coverage.</summary>
public sealed class SecondSkinLayer
{
    /// <summary>Material game path as the model stores it, e.g. "/mt_c0201a0053_rir_a.mtrl".</summary>
    public required string MaterialName { get; init; }

    /// <summary>
    /// Coverage mask (one byte per texel = opacity). Triangles whose entire UV footprint is zero are
    /// dropped, so a shell only carries the geometry its layer actually paints. Null keeps everything.
    /// </summary>
    public byte[]? Coverage { get; init; }

    public int CoverageWidth { get; init; }
    public int CoverageHeight { get; init; }

    /// <summary>
    /// Optional toe-cap mask (one byte per texel, body UV, 0 = untouched .. 255 = fully capped): where it is
    /// non-zero the shell webs the gaps between the toes rather than sleeving each one. Null = off.
    /// </summary>
    public byte[]? ToeCap { get; init; }

    public int ToeCapWidth { get; init; }
    public int ToeCapHeight { get; init; }

    /// <summary>How far the masked region inflates toward its envelope (0 = off, 1 = full).</summary>
    public float ToeCapStrength { get; init; } = 1f;

    /// <summary>
    /// Texture-sheet size to draw this layer's reinforced-toe region at, or 0 when it has none. Set to the
    /// sheet size so the region comes back texel for texel. See <see cref="ToeLine"/> and
    /// <see cref="SecondSkinWriter.Stats.ToeReinforceMaps"/>.
    /// </summary>
    public int ToeReinforceSize { get; init; }

    /// <summary>
    /// How far this layer's cloth relaxes across the cleavage (0 = off, the default; 1 = a flat span). No map:
    /// the region is the bust bones' influence intersected with this layer's <see cref="Coverage"/>. See
    /// <c>BustBridgeSolve</c>.
    /// </summary>
    public float BustBridgeStrength { get; init; }

    /// <summary>
    /// How far this layer's cloth is smoothed over the nipple (0 = off, the default; 1 = full). Independent
    /// of <see cref="BustBridgeStrength"/>. See <c>NippleSmoothTarget</c>.
    /// </summary>
    public float NippleSmoothStrength { get; init; }

    /// <summary>
    /// How far this layer's cloth spans the gluteal cleft (0 = off, the default; 1 = a flat span). Its own
    /// solve, seeded from the ONE midline hip bone rather than the bust's symmetric pair — see <c>HipBone</c>
    /// and <c>Facing</c>.
    /// </summary>
    public float CleftBridgeStrength { get; init; }

    /// <summary>
    /// How far this layer's cloth is stretched across the navel (0 = off, the default; 1 = flat). Its own solve,
    /// found from the geometry rather than any bone — see <c>LocateNavel</c> and <c>NavelFill</c>.
    /// </summary>
    public float NavelBridgeStrength { get; init; }

    /// <summary>
    /// How far this layer's shell flattens the crotch fold (0 = off, the default; 1 = flat). Carried only as
    /// the DECLARATION, like <see cref="NippleSmoothStrength"/>: the flattening is a body pass.
    /// </summary>
    public float FoldSmoothStrength { get; init; }

    /// <summary>
    /// When non-empty, this layer IS geometry: the named meshes of each <see cref="ContentGeometry.Model"/> are
    /// emitted verbatim under this layer's single material. Empty for an ordinary shell. A LIST because a
    /// material is what costs a host slot, not a mesh.
    /// </summary>
    public IReadOnlyList<ContentGeometry> Geometry { get; init; } = [];

    /// <summary>
    /// Multiplies how far the first shell is pushed off its surface, and the foot's lift, but not the gap between layers
    /// (<see cref="SecondSkinWriter.LayerPush"/>); 1 keeps the tuned offset. Set from
    /// <c>ShellSurfaceKey.PushScale</c>: a surface far smaller than a torso needs less of <see cref="BaseOffset"/>.
    /// </summary>
    public float PushScale { get; init; } = 1f;

    /// <summary>
    /// Set on a row-matcap COMPANION (plan overlay-row-matcap): the material name of the overlay shell it lies beneath, one
    /// layer in. The writer emits it after that shell, from the shell's own kept triangles, keeping only those the majority
    /// rule allows (see <see cref="SecondSkinWriter.MatcapReport"/>). Null on every other layer.
    /// </summary>
    public string? MatcapFor { get; init; }

    /// <summary>A companion's row texels at the sheet's size (see <see cref="Matcap.ShellMatcap.Masks"/>).</summary>
    public Matcap.BitMask? MatcapRow { get; init; }

    /// <summary>A companion's see-through texels at the sheet's size.</summary>
    public Matcap.BitMask? MatcapSeeThrough { get; init; }

    /// <summary>The overlay's toe-cap region at the sheet's size: see-through whatever the island says. Null for none.</summary>
    public Matcap.BitMask? MatcapToeRegion { get; init; }
}

/// <summary>
/// One imported model and the meshes of it that belong to a layer. <paramref name="KeepMaterial"/> is
/// matched against the model's own material names (leading slash included) — see
/// <see cref="SecondSkinWriter.KeepByLeaf"/>. <paramref name="MirrorUv1"/> overwrites every uv1 slot with
/// uv0, the ONE deviation from a byte-for-byte copy, set only when the material was rebuilt onto
/// <c>characterscroll.shpk</c> (it samples its scroll map with uv1).
/// </summary>
/// <param name="HiddenAttributes">
/// Attribute names this pack's own toggles switch OFF; a submesh tagged with any is dropped. Baked at build
/// time because the game gates visibility by the IMC mask of the item WORN, and this geometry rides a host.
/// </param>
/// <param name="OwnAttributes">
/// Proteus has already decided this geometry's visibility, so surviving submeshes are emitted UNTAGGED: left
/// tagged, the host's own IMC mask would judge them again. Not for a pack that toggles by NAME through
/// Penumbra's <c>Atr</c> manipulation, which still needs its tags.
/// </param>
/// <param name="DropVariantAttributes">
/// Keep every tag EXCEPT the IMC variant ones (<see cref="SecondSkinWriter.IsVariantAttribute"/>). For geometry that
/// becomes part of the host item: the tags the game drives from what else is worn — a body skin's <c>atr_ude</c>,
/// <c>atr_hij</c>, <c>atr_nek</c>, which long gloves or a high collar switch off — have to survive, while a variant
/// tag would be judged against the host item's own IMC mask, which was never written for it. Ignored with
/// <paramref name="OwnAttributes"/>, which drops every tag.
/// </param>
/// <param name="DropAttributes">
/// Tags taken off this geometry by name, every other tag kept, alongside <paramref name="DropVariantAttributes"/>: a body
/// mod's custom attributes its options switch (<c>BodyRetarget.SlotPair.TargetSwitched</c>), which would hide the skin a
/// refit brought in as soon as the user picked another option. Null or empty takes nothing off. Ignored with
/// <paramref name="OwnAttributes"/>.
/// </param>
/// <param name="DrawOnly">
/// Per mesh of <paramref name="Model"/>, the only vertices it may draw: a triangle with no corner among them is not
/// emitted (see <c>Source.DrawOnly</c>). How a body mod's skin is cut down to what the garment's own skin drew, so
/// that a body swapped in whole does not put back the faces the garment's author deleted under the cloth. Unlike
/// <paramref name="KeepMaterial"/> this belongs to the MODEL, so two geometries cut from one model share the first's.
/// </param>
/// <param name="Switches">
/// Triangles emitted once per tag set rather than once (plan genital-switches): each listed triangle that survives the
/// cut leaves its submesh and is written again in a submesh of its own per set, tagged with the tags it would carry
/// anyway plus the set's names. How a refit gives the new body's genitals the switches the garment's own had, so the
/// garment's options still hide and show them. The copies share the mesh's vertices. Null or empty emits as before.
/// Not with <paramref name="OwnAttributes"/>.
/// </param>
public sealed record ContentGeometry(
    byte[] Model, Func<string, bool> KeepMaterial, bool MirrorUv1 = false,
    IReadOnlySet<string>? HiddenAttributes = null, bool OwnAttributes = false, bool DropVariantAttributes = false,
    Dictionary<int, HashSet<ushort>>? DrawOnly = null, IReadOnlySet<string>? DropAttributes = null,
    IReadOnlyList<SubmeshSwitch>? Switches = null);

/// <summary>
/// One submesh's triangles to emit once per tag set (see <see cref="ContentGeometry.Switches"/>).
/// </summary>
/// <param name="Mesh">The mesh, numbered as the geometry model's own table numbers it (<see cref="ModelPart.Mesh"/>).</param>
/// <param name="Submesh">The submesh within it (<see cref="ModelPart.Submesh"/>).</param>
/// <param name="Ordinals">The triangles, by ordinal in the submesh's own index range (<see cref="ModelPart.Ordinals"/>);
/// null for every one.</param>
/// <param name="TagSets">One copy per set, each tagged with every name in it. Empty emits no copy.</param>
public sealed record SubmeshSwitch(int Mesh, int Submesh, IReadOnlySet<int>? Ordinals, IReadOnlyList<IReadOnlySet<string>> TagSets);

/// <summary>
/// A host's shell came out with no meshes. <see cref="ByToggle"/> separates a fault (coverage trimming
/// removed everything) from the user switching off the only thing on that host.
/// </summary>
public sealed class EmptyShellException(string message, bool byToggle) : InvalidOperationException(message)
{
    /// <summary>The pack's own show/hide toggles emptied it, rather than anything going wrong.</summary>
    public bool ByToggle { get; } = byToggle;
}
