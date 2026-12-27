using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Collection-scoped, read-only resolution through <see cref="SidecarDiscoveryService"/>: an explicit Penumbra
/// collection reads selections only from itself, while the old player-facing entry points keep their results,
/// diagnostics and metadata fast paths. Selections come through <see cref="SidecarDiscoveryService.ResolutionInputs"/>,
/// so no test needs a live Penumbra bridge or Dalamud.
/// </summary>
public class CollectionScopedResolutionTests : IDisposable
{
    private static readonly Guid Player = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid CollectionA = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly Guid CollectionB = Guid.Parse("cccccccc-0000-4000-8000-000000000003");
    private static readonly Guid Missing = Guid.Parse("dddddddd-0000-4000-8000-000000000004");
    private const string ModDirectory = "mod1";

    private readonly string temp = Path.Combine(Path.GetTempPath(), "proteus-collection-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(temp, true); } catch { }
    }

    private string NewSidecarRoot()
    {
        var root = Path.Combine(temp, Guid.NewGuid().ToString("N"), ModDirectory, SidecarDiscoveryService.SidecarSubdir);
        Directory.CreateDirectory(root);
        return root;
    }

    private static OverlayEntry Entry(ProteusMetadata meta, string sidecarRoot) =>
        new(ModDirectory, "Mod 1", 10, true, meta, sidecarRoot);

    private static void WriteManifest(string sidecarRoot, params string[] groups)
    {
        var modRoot = Path.GetDirectoryName(
            sidecarRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!;
        File.WriteAllText(Path.Combine(modRoot, "meta.json"),
            "{\"FileVersion\":4,\"Groups\":[" + string.Join(",", groups) + "]}");
    }

    private static string GroupJson(string name, params string[] options) =>
        "{\"Name\":\"" + name + "\",\"Type\":\"Multi\",\"Options\":[" +
        string.Join(",", options.Select(o => "{\"Name\":\"" + o + "\"}")) + "]}";

    private static void AssertDiagnostic(ResolutionDiagnostic expected, ResolutionDiagnostic actual)
    {
        Assert.Equal(expected.Settings, actual.Settings);
        Assert.Equal(expected.GroupCount, actual.GroupCount);
        Assert.Equal(expected.EmptyGroups.ToArray(), actual.EmptyGroups.ToArray());
        Assert.Equal(expected.MissingGroups.ToArray(), actual.MissingGroups.ToArray());
        Assert.Equal(expected.Unconditional, actual.Unconditional);
        Assert.Equal(expected.PenumbraGroups.ToArray(), actual.PenumbraGroups.ToArray());
    }

    /// <summary>
    /// The settings a collection reports, plus a call log. Only configured collections answer; an unconfigured,
    /// unreadable or empty one returns null, so a fallback to <see cref="PlayerId"/> would be visible in the log.
    /// </summary>
    private sealed class SettingsProbe
    {
        // Ordinal on purpose: the resolver must find "Masks"/"Style" as Penumbra reports them, whatever their key case.
        private readonly Dictionary<Guid, Dictionary<string, List<string>>> selections = [];
        private readonly HashSet<Guid> unreadable = [];
        private readonly ConcurrentQueue<(Guid CollectionId, string ModDirectory)> calls = [];
        private int playerIdReads;

        public Guid? PlayerId { get; set; } = Player;
        public int PlayerIdReads => Volatile.Read(ref playerIdReads);
        public IReadOnlyCollection<(Guid CollectionId, string ModDirectory)> Calls => calls;

        public SettingsProbe For(Guid collection, string group, params string[] selected)
        {
            if (!selections.TryGetValue(collection, out var groups))
                selections[collection] = groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            groups[group] = [.. selected];
            return this;
        }

        public SettingsProbe Unavailable(Guid collection)
        {
            unreadable.Add(collection);
            return this;
        }

        public SidecarDiscoveryService.ResolutionInputs Inputs() => new(
            () => { Interlocked.Increment(ref playerIdReads); return PlayerId; },
            (collection, modDirectory) =>
            {
                calls.Enqueue((collection, modDirectory));
                if (unreadable.Contains(collection) || !selections.TryGetValue(collection, out var groups))
                    return null;
                return (true, 0, groups);
            });

        public SidecarDiscoveryService Service(IPluginLog? log = null) =>
            new(null!, log ?? Substitute.For<IPluginLog>(), null, Inputs());
    }

    // ── Overlays ───────────────────────────────────────────────────────────────

    [Fact]
    public void ExplicitOverlayResolution_ReadsOnlyItsCollection_AndExplicitPlayerMatchesLegacy()
    {
        var red = new OverlayDescriptor { MaterialGamePaths = ["red.mtrl"] };
        var blue = new OverlayDescriptor { MaterialGamePaths = ["blue.mtrl"] };
        var green = new OverlayDescriptor { MaterialGamePaths = ["green.mtrl"] };
        var redRows = new List<ColorTableRowPreset> { new() { Row = 1 } };
        var blueRows = new List<ColorTableRowPreset> { new() { Row = 2 } };
        var greenRows = new List<ColorTableRowPreset> { new() { Row = 3 } };
        var meta = new ProteusMetadata
        {
            OptionGroups =
            [
                new OverlayOptionGroup
                {
                    PenumbraGroupName = "Style",
                    Options =
                    [
                        new OverlayOption { Name = "Red",   Overlays = [red],   ColorTableRows = redRows },
                        new OverlayOption { Name = "Blue",  Overlays = [blue],  ColorTableRows = blueRows },
                        new OverlayOption { Name = "Green", Overlays = [green], ColorTableRows = greenRows },
                    ],
                },
            ],
        };
        var sidecar = NewSidecarRoot();
        WriteManifest(sidecar, GroupJson("Style", "Red", "Blue", "Green"));
        var entry = Entry(meta, sidecar);
        var probe = new SettingsProbe()
            .For(Player, "style", "green")
            .For(CollectionA, "style", "red")
            .For(CollectionB, "Style", "blue");
        var service = probe.Service();

        var a = service.ResolveActiveOverlays(entry, CollectionA, out var diagA);
        var aOverlay = Assert.Single(a);
        Assert.Same(red, aOverlay.Descriptor);
        Assert.Same(redRows, aOverlay.ColorTableRows);
        Assert.Equal("Style", aOverlay.OptionGroup);
        Assert.Equal("Red", aOverlay.Option);
        Assert.Equal(0, aOverlay.GroupOrder);
        Assert.Equal(SettingsRead.Ok, diagA.Settings);
        Assert.Equal(1, diagA.GroupCount);
        Assert.Empty(diagA.EmptyGroups);
        Assert.Empty(diagA.MissingGroups);
        Assert.False(diagA.Unconditional);
        Assert.Equal(["Style"], diagA.PenumbraGroups);

        var b = service.ResolveActiveOverlays(entry, CollectionB, out var diagB);
        var bOverlay = Assert.Single(b);
        Assert.Same(blue, bOverlay.Descriptor);
        Assert.Same(blueRows, bOverlay.ColorTableRows);
        Assert.Equal("Blue", bOverlay.Option);
        Assert.Equal(0, bOverlay.GroupOrder);
        Assert.Equal(SettingsRead.Ok, diagB.Settings);
        Assert.Equal(0, probe.PlayerIdReads);   // explicit calls never ask for the player's collection

        var playerLegacy = service.ResolveActiveOverlays(entry, out var legacyDiag);
        var playerOverlay = Assert.Single(playerLegacy);
        Assert.Same(green, playerOverlay.Descriptor);
        Assert.Same(greenRows, playerOverlay.ColorTableRows);
        Assert.Equal("Green", playerOverlay.Option);
        Assert.Equal(1, probe.PlayerIdReads);

        var playerExplicit = service.ResolveActiveOverlays(entry, Player, out var explicitDiag);
        var explicitOverlay = Assert.Single(playerExplicit);
        Assert.Same(playerOverlay.Descriptor, explicitOverlay.Descriptor);
        Assert.Same(playerOverlay.ColorTableRows, explicitOverlay.ColorTableRows);
        Assert.Equal(playerOverlay.OptionGroup, explicitOverlay.OptionGroup);
        Assert.Equal(playerOverlay.Option, explicitOverlay.Option);
        Assert.Equal(playerOverlay.GroupOrder, explicitOverlay.GroupOrder);
        AssertDiagnostic(legacyDiag, explicitDiag);
        Assert.Equal(1, probe.PlayerIdReads);   // explicit player collection asks for Player, not GetPlayerCollectionId

        Assert.Equal(
            [CollectionA, CollectionB, Player, Player],
            probe.Calls.Select(c => c.CollectionId));
        Assert.All(probe.Calls, c => Assert.Equal(ModDirectory, c.ModDirectory));
        Assert.Equal(10, entry.Priority);
        Assert.True(entry.Enabled);
    }

    // ── Content ────────────────────────────────────────────────────────────────

    [Fact]
    public void ExplicitContentResolution_IsPerCollection_AndKeepsUnconditionalPieces()
    {
        var top = new ContentPiece { Model = "top/model.mdl" };
        var topRows = new List<ColorTableRowPreset> { new() { Row = 1 } };
        var topGlow = new GearSettingsPreset { Scroll = "top.png" };
        var aPiece = new ContentPiece { Model = "a/model.mdl" };
        var bPiece = new ContentPiece { Model = "b/model.mdl" };
        var aRows = new List<ColorTableRowPreset> { new() { Row = 2 } };
        var bRows = new List<ColorTableRowPreset> { new() { Row = 3 } };
        var aGlow = new GearSettingsPreset { Scroll = "a.png", ScrollSpeedX = 0.25f };
        var bGlow = new GearSettingsPreset { Scroll = "b.png", ScrollSpeedX = 0.75f };
        var meta = new ProteusMetadata
        {
            Content = [top],
            ColorTableRows = topRows,
            ContentGlow = topGlow,
            ContentGroups =
            [
                new ContentOptionGroup
                {
                    PenumbraGroupName = "Top",
                    Options =
                    [
                        new ContentOption { Name = "A", Pieces = [aPiece], ColorTableRows = aRows, Glow = aGlow },
                        new ContentOption { Name = "B", Pieces = [bPiece], ColorTableRows = bRows, Glow = bGlow },
                    ],
                },
            ],
        };
        var sidecar = NewSidecarRoot();
        WriteManifest(sidecar, GroupJson("Top", "A", "B"));
        var entry = Entry(meta, sidecar);
        var probe = new SettingsProbe()
            .For(Player, "top", "a")
            .For(CollectionA, "top", "a")
            .For(CollectionB, "TOP", "b");
        var service = probe.Service();

        var a = service.ResolveActiveContent(entry, CollectionA, out var diagA);
        Assert.Collection(a,
            r =>
            {
                Assert.Same(top, r.Piece);
                Assert.Same(topRows, r.ColorTableRows);
                Assert.Same(topGlow, r.Glow);
                Assert.Null(r.OptionGroup);
                Assert.Null(r.Option);
            },
            r =>
            {
                Assert.Same(aPiece, r.Piece);
                Assert.Same(aRows, r.ColorTableRows);
                Assert.Same(aGlow, r.Glow);
                Assert.Equal("Top", r.OptionGroup);
                Assert.Equal("A", r.Option);
                Assert.Equal(0, r.GroupOrder);
            });
        Assert.Equal(SettingsRead.Ok, diagA.Settings);
        Assert.Equal(1, diagA.GroupCount);
        Assert.True(diagA.Unconditional);
        Assert.Equal(["Top"], diagA.PenumbraGroups);
        Assert.Equal(0, probe.PlayerIdReads);

        var b = service.ResolveActiveContent(entry, CollectionB, out var diagB);
        Assert.Collection(b,
            r => Assert.Same(top, r.Piece),
            r =>
            {
                Assert.Same(bPiece, r.Piece);
                Assert.Same(bRows, r.ColorTableRows);
                Assert.Same(bGlow, r.Glow);
                Assert.Equal("Top", r.OptionGroup);
                Assert.Equal("B", r.Option);
                Assert.Equal(0, r.GroupOrder);
            });
        Assert.Equal(SettingsRead.Ok, diagB.Settings);
        Assert.Equal(0, probe.PlayerIdReads);

        var legacy = service.ResolveActiveContent(entry, out var legacyDiag);
        var explicitPlayer = service.ResolveActiveContent(entry, Player, out var explicitDiag);
        Assert.Collection(legacy, r => Assert.Same(top, r.Piece), r => Assert.Same(aPiece, r.Piece));
        Assert.Collection(explicitPlayer, r => Assert.Same(top, r.Piece), r => Assert.Same(aPiece, r.Piece));
        AssertDiagnostic(legacyDiag, explicitDiag);
        Assert.Equal(1, probe.PlayerIdReads);
        Assert.Equal(
            [CollectionA, CollectionB, Player, Player],
            probe.Calls.Select(c => c.CollectionId));
    }

    // ── Masks and mask assets ──────────────────────────────────────────────────

    [Fact]
    public void ExplicitMaskResolution_IsPerCollection_OrdersByManifest_AndExcludesToeCap()
    {
        var sidecar = NewSidecarRoot();
        WriteManifest(sidecar, GroupJson("Masks", "Alpha", "Beta", "Toe Cap", "Missing"));
        var masks = Path.Combine(sidecar, "Masks");
        Directory.CreateDirectory(masks);
        foreach (var file in new[] { "Alpha.png", "Alpha_n.png", "Beta.dds", "Beta_n.tex", "Beta_id.png", "Toe Cap.png" })
            File.WriteAllBytes(Path.Combine(masks, file), [0]);
        var entry = Entry(new ProteusMetadata(), sidecar);
        var probe = new SettingsProbe()
            .For(Player, "masks", "Alpha")
            .For(CollectionA, "masks", "Toe Cap", "Beta", "Missing")
            .For(CollectionB, "MASKS", "Beta", "Toe Cap", "Alpha");
        var service = probe.Service();

        var aMasks = service.ResolveActiveMasks(entry, CollectionA);
        Assert.Equal([Path.Combine(masks, "Beta.dds")], aMasks);
        var aAsset = Assert.Single(service.ResolveActiveMaskAssets(entry, CollectionA));
        Assert.Equal(Path.Combine(masks, "Beta.dds"), aAsset.MaskPath);
        Assert.Equal(Path.Combine(masks, "Beta_n.tex"), aAsset.NormalPath);
        Assert.Equal(Path.Combine(masks, "Beta_id.png"), aAsset.IndexPath);

        var bMasks = service.ResolveActiveMasks(entry, CollectionB);
        Assert.Equal([Path.Combine(masks, "Alpha.png"), Path.Combine(masks, "Beta.dds")], bMasks);
        var bAssets = service.ResolveActiveMaskAssets(entry, CollectionB);
        Assert.Collection(bAssets,
            x =>
            {
                Assert.Equal(Path.Combine(masks, "Alpha.png"), x.MaskPath);
                Assert.Equal(Path.Combine(masks, "Alpha_n.png"), x.NormalPath);
                Assert.Null(x.IndexPath);
            },
            x =>
            {
                Assert.Equal(Path.Combine(masks, "Beta.dds"), x.MaskPath);
                Assert.Equal(Path.Combine(masks, "Beta_n.tex"), x.NormalPath);
                Assert.Equal(Path.Combine(masks, "Beta_id.png"), x.IndexPath);
            });
        Assert.Equal(0, probe.PlayerIdReads);

        // The legacy player path still reads the player's collection, and explicit Player agrees with it.
        Assert.Equal([Path.Combine(masks, "Alpha.png")], service.ResolveActiveMasks(entry));
        Assert.Equal(1, probe.PlayerIdReads);
        Assert.Equal(service.ResolveActiveMasks(entry), service.ResolveActiveMasks(entry, Player));
        Assert.Equal(service.ResolveActiveMaskAssets(entry), service.ResolveActiveMaskAssets(entry, Player));
        Assert.Equal(3, probe.PlayerIdReads);   // legacy masks + legacy masks + legacy assets; explicit calls do not add

        // Existing mask files make a fallback to Player visible: a missing or empty collection must stay empty.
        Assert.Empty(service.ResolveActiveMasks(entry, Missing));
        Assert.Empty(service.ResolveActiveMaskAssets(entry, Missing));
        Assert.Empty(service.ResolveActiveMasks(entry, Guid.Empty));
        Assert.Empty(service.ResolveActiveMaskAssets(entry, Guid.Empty));
        Assert.Equal(3, probe.PlayerIdReads);
        Assert.Equal(
            [CollectionA, CollectionA, CollectionB, CollectionB, Player, Player, Player, Player, Player,
             Missing, Missing, Guid.Empty, Guid.Empty],
            probe.Calls.Select(c => c.CollectionId));
    }

    // ── Fast paths and the player fallback ────────────────────────────────────

    [Fact]
    public void FastPaths_AndNullBridge_NeverReadCollectionOrSettings()
    {
        var flatDescriptor = new OverlayDescriptor { MaterialGamePaths = ["flat.mtrl"] };
        var flatRows = new List<ColorTableRowPreset> { new() { Row = 4 } };
        var flat = Entry(new ProteusMetadata { Overlays = [flatDescriptor], ColorTableRows = flatRows }, "/unused");
        var noGroups = Entry(new ProteusMetadata { Overlays = [], OptionGroups = null }, "/unused");
        var topPiece = new ContentPiece { Model = "body/model.mdl" };
        var contentRows = new List<ColorTableRowPreset> { new() { Row = 5 } };
        var unconditional = Entry(new ProteusMetadata { Content = [topPiece], ColorTableRows = contentRows }, "/unused");
        var gatedTop = new ContentPiece { Model = "body/gated.mdl", GateOption = "Off" };
        var gatedOnly = Entry(new ProteusMetadata { Content = [gatedTop] }, "/unused");
        var noContent = Entry(new ProteusMetadata(), "/unused");

        var probe = new SettingsProbe();
        var service = probe.Service();

        List<ResolvedOverlay> Overlays(OverlayEntry e, Guid? collection, out ResolutionDiagnostic diag) =>
            collection is { } id ? service.ResolveActiveOverlays(e, id, out diag)
                                 : service.ResolveActiveOverlays(e, out diag);
        List<ResolvedContent> Content(OverlayEntry e, Guid? collection, out ResolutionDiagnostic diag) =>
            collection is { } id ? service.ResolveActiveContent(e, id, out diag)
                                 : service.ResolveActiveContent(e, out diag);

        foreach (var collection in new Guid?[] { null, CollectionA, Player })
        {
            var flatResult = Overlays(flat, collection, out var flatDiag);
            var flatOverlay = Assert.Single(flatResult);
            Assert.Same(flatDescriptor, flatOverlay.Descriptor);
            Assert.Same(flatRows, flatOverlay.ColorTableRows);
            Assert.Null(flatOverlay.OptionGroup);
            Assert.Null(flatOverlay.Option);
            Assert.Equal(int.MaxValue, flatOverlay.GroupOrder);
            Assert.Equal(SettingsRead.NotAsked, flatDiag.Settings);
            Assert.True(flatDiag.Unconditional);
            Assert.Empty(flatDiag.PenumbraGroups);

            var noGroupResult = Overlays(noGroups, collection, out var noGroupDiag);
            Assert.Empty(noGroupResult);
            Assert.Equal(ResolutionDiagnostic.None.Settings, noGroupDiag.Settings);
            Assert.Equal(0, noGroupDiag.GroupCount);
            Assert.False(noGroupDiag.Unconditional);

            var contentResult = Content(unconditional, collection, out var contentDiag);
            var content = Assert.Single(contentResult);
            Assert.Same(topPiece, content.Piece);
            Assert.Same(contentRows, content.ColorTableRows);
            Assert.Null(content.Glow);
            Assert.Null(content.OptionGroup);
            Assert.Null(content.Option);
            Assert.Equal(SettingsRead.NotAsked, contentDiag.Settings);
            Assert.True(contentDiag.Unconditional);
            Assert.Empty(contentDiag.PenumbraGroups);

            // needsSettings is false (no groups, no piece group): the top-level gate still applies, with no read.
            var gatedResult = Content(gatedOnly, collection, out var gatedDiag);
            Assert.Empty(gatedResult);
            Assert.Equal(SettingsRead.NotAsked, gatedDiag.Settings);
            Assert.True(gatedDiag.Unconditional);

            var noContentResult = Content(noContent, collection, out var noContentDiag);
            Assert.Empty(noContentResult);
            Assert.Equal(ResolutionDiagnostic.None.Settings, noContentDiag.Settings);
        }

        Assert.Equal(0, probe.PlayerIdReads);
        Assert.Empty(probe.Calls);

        // Existing null-bridge fast paths keep working, and the explicit overloads share those fast paths.
        var nullBridge = new SidecarDiscoveryService(null!, Substitute.For<IPluginLog>());
        Assert.Single(nullBridge.ResolveActiveOverlays(flat, CollectionA));
        Assert.Empty(nullBridge.ResolveActiveOverlays(noGroups, CollectionA));
        Assert.Single(nullBridge.ResolveActiveContent(unconditional, CollectionA));
        Assert.Empty(nullBridge.ResolveActiveContent(noContent, CollectionA));
    }

    [Fact]
    public void UnreadableOrEmptyCollection_DoesNotFallBackToPlayer()
    {
        var red = new OverlayDescriptor { MaterialGamePaths = ["red.mtrl"] };
        var overlayMeta = new ProteusMetadata
        {
            OptionGroups =
            [
                new OverlayOptionGroup
                {
                    PenumbraGroupName = "Style",
                    Options = [new OverlayOption { Name = "Red", Overlays = [red] }],
                },
            ],
        };
        var overlayRoot = NewSidecarRoot();
        WriteManifest(overlayRoot, GroupJson("Style", "Red"));
        var overlayEntry = Entry(overlayMeta, overlayRoot);

        var top = new ContentPiece { Model = "top/model.mdl" };
        var gated = new ContentPiece { Model = "gated/model.mdl" };
        var contentMeta = new ProteusMetadata
        {
            Content = [top],
            ContentGroups =
            [
                new ContentOptionGroup
                {
                    PenumbraGroupName = "Top",
                    Options = [new ContentOption { Name = "Worn", Pieces = [gated] }],
                },
            ],
        };
        var contentEntry = Entry(contentMeta, "/unused");
        var maskEntry = Entry(new ProteusMetadata(), overlayRoot);
        var probe = new SettingsProbe()
            .For(Player, "Style", "Red")
            .For(Player, "Top", "Worn")
            .Unavailable(Missing);
        var service = probe.Service();

        var overlays = service.ResolveActiveOverlays(overlayEntry, Missing, out var missingDiag);
        Assert.Empty(overlays);
        Assert.Equal(SettingsRead.Unavailable, missingDiag.Settings);
        Assert.Equal(1, missingDiag.GroupCount);
        Assert.Equal(["Style"], missingDiag.EmptyGroups);
        Assert.Empty(missingDiag.MissingGroups);
        Assert.Equal(["Style"], missingDiag.PenumbraGroups);
        Assert.False(missingDiag.Unconditional);

        var emptyOverlays = service.ResolveActiveOverlays(overlayEntry, Guid.Empty, out var emptyDiag);
        Assert.Empty(emptyOverlays);
        Assert.Equal(SettingsRead.Unavailable, emptyDiag.Settings);
        Assert.Equal(0, probe.PlayerIdReads);

        var content = service.ResolveActiveContent(contentEntry, Missing, out var contentDiag);
        var kept = Assert.Single(content);
        Assert.Same(top, kept.Piece);
        Assert.Equal(SettingsRead.Unavailable, contentDiag.Settings);
        Assert.Equal(1, contentDiag.GroupCount);
        Assert.Empty(contentDiag.EmptyGroups);
        Assert.Empty(contentDiag.MissingGroups);
        Assert.True(contentDiag.Unconditional);
        Assert.Empty(contentDiag.PenumbraGroups);
        Assert.Single(service.ResolveActiveContent(contentEntry, Guid.Empty, out var emptyContentDiag));
        Assert.Equal(SettingsRead.Unavailable, emptyContentDiag.Settings);
        Assert.Equal(0, probe.PlayerIdReads);

        Assert.Empty(service.ResolveActiveMasks(maskEntry, Missing));
        Assert.Empty(service.ResolveActiveMaskAssets(maskEntry, Missing));
        Assert.Empty(service.ResolveActiveMasks(maskEntry, Guid.Empty));
        Assert.Empty(service.ResolveActiveMaskAssets(maskEntry, Guid.Empty));
        Assert.Equal(0, probe.PlayerIdReads);
        Assert.Equal(
            [Missing, Guid.Empty, Missing, Guid.Empty, Missing, Missing, Guid.Empty, Guid.Empty],
            probe.Calls.Select(c => c.CollectionId));
        Assert.All(probe.Calls, c => Assert.NotEqual(Player, c.CollectionId));
    }

    [Fact]
    public void GroupedDiagnostics_KeepEmptyAndMissingGroupSemantics()
    {
        var descriptor = new OverlayDescriptor { MaterialGamePaths = ["x.mtrl"] };
        var meta = new ProteusMetadata
        {
            OptionGroups =
            [
                new OverlayOptionGroup
                {
                    PenumbraGroupName = "Known",
                    Options = [new OverlayOption { Name = "A", Overlays = [descriptor] }],
                },
                new OverlayOptionGroup
                {
                    PenumbraGroupName = "Renamed",
                    Options = [new OverlayOption { Name = "A", Overlays = [descriptor] }],
                },
                new OverlayOptionGroup { PenumbraGroupName = "NoOptions", Options = [] },
            ],
        };
        var withManifest = NewSidecarRoot();
        WriteManifest(withManifest, GroupJson("Known", "A"), GroupJson("Other", "A"));
        var probe = new SettingsProbe().For(CollectionA, "Known");
        var service = probe.Service();

        var resolved = service.ResolveActiveOverlays(Entry(meta, withManifest), CollectionA, out var diag);
        Assert.Empty(resolved);
        Assert.Equal(SettingsRead.Ok, diag.Settings);
        Assert.Equal(2, diag.GroupCount);   // NoOptions has no options and is not counted
        Assert.Equal(["Known"], diag.EmptyGroups);
        Assert.Equal(["Renamed"], diag.MissingGroups);
        Assert.Equal(["Known", "Other"], diag.PenumbraGroups);

        // An unreadable manifest must not make every group look missing.
        Assert.Empty(service.ResolveActiveOverlays(Entry(meta, NewSidecarRoot()), CollectionA, out var noManifest));
        Assert.Equal(SettingsRead.Ok, noManifest.Settings);
        Assert.Equal(["Known", "Renamed"], noManifest.EmptyGroups);
        Assert.Empty(noManifest.MissingGroups);
        Assert.Empty(noManifest.PenumbraGroups);
    }

    // ── Concurrency ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConcurrentExplicitResolution_UsesOnlyEachCallsCollection()
    {
        var red = new OverlayDescriptor { MaterialGamePaths = ["red.mtrl"] };
        var blue = new OverlayDescriptor { MaterialGamePaths = ["blue.mtrl"] };
        var meta = new ProteusMetadata
        {
            OptionGroups =
            [
                new OverlayOptionGroup
                {
                    PenumbraGroupName = "Style",
                    Options =
                    [
                        new OverlayOption { Name = "Red", Overlays = [red] },
                        new OverlayOption { Name = "Blue", Overlays = [blue] },
                    ],
                },
            ],
        };
        var sidecar = NewSidecarRoot();
        WriteManifest(sidecar, GroupJson("Style", "Red", "Blue"));
        var entry = Entry(meta, sidecar);
        var probe = new SettingsProbe()
            .For(Player, "Style", "Red")
            .For(CollectionA, "Style", "Red")
            .For(CollectionB, "Style", "Blue");
        var service = probe.Service();
        const int iterations = 25;

        var aTask = Task.Run(() =>
        {
            for (var i = 0; i < iterations; i++)
                Assert.Same(red, Assert.Single(service.ResolveActiveOverlays(entry, CollectionA)).Descriptor);
        });
        var bTask = Task.Run(() =>
        {
            for (var i = 0; i < iterations; i++)
                Assert.Same(blue, Assert.Single(service.ResolveActiveOverlays(entry, CollectionB)).Descriptor);
        });
        await Task.WhenAll(aTask, bTask);

        Assert.Equal(0, probe.PlayerIdReads);
        Assert.Equal(iterations * 2, probe.Calls.Count);
        Assert.Equal(iterations, probe.Calls.Count(c => c.CollectionId == CollectionA));
        Assert.Equal(iterations, probe.Calls.Count(c => c.CollectionId == CollectionB));
        Assert.Equal(10, entry.Priority);
        Assert.True(entry.Enabled);
    }
}
