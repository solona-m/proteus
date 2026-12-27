using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Interop;

namespace Proteus.Services.ActorHost;

/// <summary>One actor-table entry this host run is about. A pointer is only valid while the actor stays in the table.</summary>
public sealed record ActorHostIdentity(
    int ObjectIndex,
    nint GameObjectAddress,
    nint DrawObjectAddress,
    string Name,
    string Kind);

/// <summary>Model paths already read for this actor (game paths). M3 must never fall back to the local player's sets.</summary>
public sealed record ActorHostModelSet
{
    public IReadOnlyDictionary<string, string> EquippedParts { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> EquippedAccessories { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> MetModels { get; init; } = [];
    public IReadOnlyDictionary<string, string> BareBodyModels { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> HumanParts { get; init; } = [];
}

/// <summary>
/// Immutable snapshot of one non-local actor's inputs for M3. Built on the framework thread before any temporary
/// collection is assigned (the original collection is what resolves selections); it never contains local-player
/// pointers or settings. <see cref="Resources"/> is the actor's own resolved resource map.
/// </summary>
public sealed record ActorHostContext
{
    public required ActorHostIdentity Identity { get; init; }
    public required Guid CollectionId { get; init; }
    public string CollectionName { get; init; } = string.Empty;
    public bool IndividualSet { get; init; }
    /// <summary>The validated collection the actor is actually DRAWN with; differs from <see cref="CollectionId"/> when
    /// another plugin/our temp collection overrides the permanent one. Publishing must refuse to replace a different one.</summary>
    public Guid DrawCollectionId { get; init; }
    public string DrawCollectionName { get; init; } = string.Empty;
    /// <summary>True only when Penumbra returned a validated draw collection for this actor. An unknown draw collection
    /// must never be treated as equal to the original collection for publishing.</summary>
    public bool DrawCollectionVerified { get; init; }
    public string? CharacterCode { get; init; }
    public string? DrawnRaceCode { get; init; }
    public string? BodyType { get; init; }
    public bool WearerIsMan { get; init; }
    public IReadOnlySet<string> ActiveMaterialGamePaths { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public ActorHostModelSet Models { get; init; } = new();
    public IReadOnlyDictionary<string, HashSet<string>> BodyShapes { get; init; } =
        new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<EquippedSlotVariants.Slot> SlotVariants { get; init; } = [];
    public IReadOnlySet<string> HiddenParts { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, ulong> Worn { get; init; } = new Dictionary<string, ulong>();
    public IReadOnlyList<string> BoundModDirectories { get; init; } = [];
    public IReadOnlyDictionary<string, HashSet<string>> Resources { get; init; } =
        new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Overlays resolved from the actor's original collection for one entry. <see cref="AboveGearIndices"/> is optional:
/// indexes into <see cref="Overlays"/> that sit above a Gear layer in the same look (the same input the local route
/// uses); empty for the common single-overlay/single-group case.
/// </summary>
public sealed record ActorHostResolvedEntry(
    OverlayEntry Entry,
    IReadOnlyList<ResolvedOverlay> Overlays,
    IReadOnlySet<int>? AboveGearIndices = null);

/// <summary>
/// A host candidate for a second-skin shell. <see cref="RequiresEqdp"/> marks a carrier-style host (it needs an EQDP
/// manipulation on the actor's gear); the first actor slice does not allow those. An equipment-part append host has
/// <see cref="RequiresEqdp"/> false.
/// </summary>
public sealed record ActorHostCandidate(
    string Kind,
    string Slot,
    string ModelPath,
    bool Append,
    bool RequiresEqdp,
    string Source);

/// <summary>One resolved overlay after the same promotion decision the local route uses.</summary>
public sealed record ActorHostPlannedOverlay(
    OverlayEntry Entry,
    ResolvedOverlay Overlay,
    OverlayLayer SourceLayer,
    OverlayLayer RenderedLayer,
    bool Promoted,
    bool GeometryWanted,
    bool CanShell,
    string Shader,
    bool AboveGear);

/// <summary>
/// Actor plan produced before any build or publish. <see cref="Go"/> is deliberately narrow: it means there is at least
/// one Gear/second-skin overlay, at least one non-EQDP host candidate, and no blocker — not that composition succeeded.
/// </summary>
public sealed record ActorHostPlan
{
    public required ActorHostContext Context { get; init; }
    public IReadOnlyList<ActorHostPlannedOverlay> Overlays { get; init; } = [];
    public IReadOnlyList<ActorHostCandidate> Hosts { get; init; } = [];
    public IReadOnlyList<string> Blockers { get; init; } = [];

    public IReadOnlyList<ActorHostPlannedOverlay> ShellOverlays
        => Overlays.Where(o => o.RenderedLayer == OverlayLayer.Gear).ToList();

    /// <summary>Overlays that stay on the body's own material and are composited into its skin textures, exactly as the
    /// original local route routes non-Gear layers to <c>byMaterial</c> / <c>CompositeSkin</c>.</summary>
    public IReadOnlyList<ActorHostPlannedOverlay> SkinOverlays
        => Overlays.Where(o => o.RenderedLayer == OverlayLayer.Skin).ToList();

    public IReadOnlyList<ActorHostCandidate> UsableHosts
        => Hosts.Where(h => h.Append && !h.RequiresEqdp).ToList();

    public bool RequiresShell => Overlays.Any(o => o.RenderedLayer == OverlayLayer.Gear);

    /// <summary>True when at least one enabled overlay resolved and nothing blocks its route. A Skin-only look needs no
    /// second-skin host; a Gear layer still needs an append host. Hosts has already been filtered by the planner's policy;
    /// Go does not re-apply the append-only filter.</summary>
    public bool Go => Overlays.Count > 0 && Blockers.Count == 0 && (!RequiresShell || Hosts.Count > 0);
}

/// <summary>Output of an isolated actor composition, before publishing; paths are absolute and never the local output root.</summary>
public sealed record ActorHostComposeResult(
    string OutputRoot,
    IReadOnlyDictionary<string, string> Redirects,
    IReadOnlyList<object> Manipulations,
    string ManipulationString,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Warnings)
{
    public bool HasManipulations => Manipulations.Count > 0;
}

/// <summary>Builds a shell for one actor context; must not share mutable caches with the local compositor.</summary>
public interface IActorHostComposer
{
    ActorHostComposeResult Compose(ActorHostContext context, ActorHostPlan plan, string outputRoot);
}

/// <summary>What a publisher must register on an actor's private temporary collection; filled in by the composer.</summary>
public sealed record ActorHostPublishRequest
{
    public required ActorHostContext Context { get; init; }
    public required ActorHostPlan Plan { get; init; }
    public required ActorHostComposeResult Composition { get; init; }
}

/// <summary>Opaque handle for cleaning up one publish: delete only these temp tags/collection, then redraw the actor if still present.</summary>
public sealed record ActorHostTempTag(string Tag, int Priority);

public sealed record ActorHostPublishReceipt(
    ActorHostIdentity Identity,
    Guid OriginalCollection,
    Guid OriginalDrawCollection,
    Guid TemporaryCollection,
    IReadOnlyList<ActorHostTempTag> TempMods,
    string OutputRoot,
    IReadOnlyList<string> OutputFiles);

/// <summary>
/// The local player's most recent actor-host compose/publish outcome. Unified actor-host owns local composition while
/// the old local compositor is suppressed, so the original status footer's <c>CompositorService.LastResult</c> stays
/// empty; this is what the footer shows instead for actor #0.
/// </summary>
public sealed record ActorHostLocalResult(
    int ActorIndex,
    string ActorName,
    bool Success,
    int Redirects,
    int Files,
    string? Error,
    DateTime CompletedUtc);

/// <summary>
/// Generalized M2 carrier: create a private collection, freeze the actor's current resolved resources, add the composer's
 /// redirects, redraw only this actor, and later remove exactly what it added. No persistent settings or files.
/// </summary>
public interface IActorHostPublisher
{
    IReadOnlyList<string> Validate(ActorHostPublishRequest request);
    ActorHostPublishReceipt? Publish(ActorHostPublishRequest request);
    IReadOnlyList<string> Rollback(ActorHostPublishReceipt receipt);
}
