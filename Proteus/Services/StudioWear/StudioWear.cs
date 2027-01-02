using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Interop;
using Penumbra.Api.Enums;

namespace Proteus.Services;

/// <summary>What <see cref="StudioWear"/> asks of Penumbra, Glamourer and auto refit, as a seam so it is tested without the
/// game. Framework thread.</summary>
internal interface IStudioWearGame
{
    Guid? Collection();
    /// <summary>The mod's settings as they apply, temporary ones included; null when the collection has none for it.</summary>
    PenumbraBridge.ModSettingsSnapshot? Settings(Guid collection, string mod);
    /// <summary>The ticks in the collection itself, beneath a hold.</summary>
    IReadOnlyDictionary<string, List<string>>? TickedBeneath(Guid collection, string mod);
    /// <summary>Whether the temporary setting on the mod is a design's, placed by Proteus.</summary>
    bool HeldByProteus(Guid collection, string mod);
    /// <summary>Who placed the temporary setting on the mod.</summary>
    string HolderOf(Guid collection, string mod);
    bool Enable(Guid collection, string mod);
    bool SetOption(Guid collection, string mod, string group, IReadOnlyList<string> options);
    bool ChangeHold(Guid collection, string mod, string group, IReadOnlyList<string> options);
    /// <summary>The file a game path draws for the player: a path on disk, or the game path itself.</summary>
    string? Resolve(string gamePath);
    IEnumerable<string> DrawnModels();
    /// <summary>Whether the game itself ships a file at a game path.</summary>
    bool GameHas(string gamePath);
    /// <summary>The items wearing a model; null while they are still being read.</summary>
    IReadOnlyList<StudioWearPlan.Item>? Items(string slotLabel, int set);
    (int Race, bool Male)? Player();
    /// <summary>Whether an invisible item of Proteus's that carries an overlay is in the slot.</summary>
    bool CarrierIn(string slot);
    /// <summary>Put an item on; null when it is, else why not ("unavailable" without Glamourer).</summary>
    string? Equip(string slot, ulong item);
    void LeaveAsChosen(string mod);
    void Redraw();
}

/// <summary>
/// Puts a model picked in the Studio on the character: its option ticked, its mod switched on when it was off, and an item
/// that wears it equipped when none is. Only ever for a click of the player's, and only while
/// <see cref="Configuration.StudioWearPicks"/> is on. It changes nothing it cannot be sure of — a
/// mod another plugin holds, an option it cannot tell — never a mod's priority, and says what kept the pick from showing.
/// </summary>
/// <param name="enabled">The player's setting, read at each pick.</param>
internal sealed class StudioWear(IStudioWearGame game, Func<bool> enabled, Dalamud.Plugin.Services.IPluginLog? log = null)
{
    /// <param name="Message">What the player should know; empty when the pick simply shows.</param>
    /// <param name="Showing">The pick's file is the one drawn for its game path now.</param>
    /// <param name="Codes">What happened, for the log and the test harness.</param>
    internal sealed record Result(string Message, bool Showing, IReadOnlyList<string> Codes);

    /// <param name="row">The model picked, as the Studio lists it.</param>
    /// <param name="equip">Equips in the game's stead: the test harness's, which records what was worn.</param>
    internal Result Put(string modRoot, PenumbraModMeta.Redirect row, Func<string, ulong, string?>? equip = null)
    {
        string mod = Path.GetFileName(modRoot.TrimEnd('/', '\\'));
        var said = new List<string>();
        var codes = new List<string>();
        void Say(string code, string text) { codes.Add(code); said.Add(text); }
        bool ownRace = false;
        Result Done(bool showing)
        {
            if (showing && ownRace)
                Say("race-model", ProteusLoc.Localize("Parts.Wear.RaceModel",
                    "The same option has the model your character's race uses, so that one is used instead of this one."));
            log?.Information("[Proteus] Studio: picked {0} ({1}) in {2}: {3}", row.File, row.Source, mod,
                             codes.Count == 0 ? "already on" : string.Join(", ", codes));
            return new Result(string.Join(" ", said), showing, codes);
        }

        // The player switched this off in Settings: nothing is asked of the game, and auto refit isn't held off either.
        if (!enabled())
        {
            codes.Add("setting-off");
            return Done(false);
        }
        if (game.Collection() is not { } collection)
        {
            Say("no-penumbra", ProteusLoc.Localize("Parts.Wear.NoPenumbra", "Penumbra isn't available, so this size wasn't switched on."));
            return Done(false);
        }
        // Before anything changes: a refit of this mod must not take the pick off again.
        game.LeaveAsChosen(mod);

        // Held or broken, which options change the piece isn't known: nothing is switched on beside them.
        if (PenumbraModMeta.TryReadAllRedirectsNow(modRoot) is not { } redirects)
        {
            Say("unreadable", string.Format(ProteusLoc.Localize("Parts.Wear.Unclear.Fmt",
                "\"{0}\" can't be switched on from here; pick it in Penumbra."),
                row.Source.Length > 0 ? row.Source : Path.GetFileName(row.File)));
            return Done(false);
        }
        // An imported pack's piece is drawn from Proteus's own mod: its option can be ticked, the rest says nothing of it.
        bool published = redirects.Any(r => StudioWearPlan.SamePath(r.GamePath, row.GamePath) && StudioWearPlan.SamePath(r.File, row.File));
        // Another race's model of the piece is the one drawn: that one, when the same option has it; else the pick can't show.
        if (published && StudioWearPlan.GearOf(row.GamePath) is { } piece && game.DrawnModels().ToList() is var models
            && StudioWearPlan.RaceOf(models) is { } race
            && StudioWearPlan.DrawnInstead(row.GamePath, race, models, game.GameHas) is { } instead && !ChangesRaces(modRoot, piece.Set))
        {
            var source = row.Source;
            var drawnOne = redirects.Where(r => StudioWearPlan.SamePath(r.GamePath, instead)
                                                && string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase)).ToList();
            if (drawnOne.Count == 0)
            {
                Say("other-race", ProteusLoc.Localize("Parts.Wear.OtherRace",
                    "Your character draws another race's model of this piece, so this one can't show and nothing was changed."));
                return Done(false);
            }
            row = drawnOne[0];
            ownRace = true;
        }
        bool Showing() => game.Resolve(row.GamePath) is { } drawn && Path.IsPathRooted(drawn)
                          && ModPath.TryResolve(modRoot, row.File, out string file)
                          && PenumbraModMeta.SameFile(Path.GetFullPath(drawn), Path.GetFullPath(file));

        var settings = game.Settings(collection, mod);
        bool on = settings is { Enabled: true };
        bool switched = false;
        if (!on || !published || !Showing())
        {
            bool held = settings is { Temporary: true };
            if (held && (!on || !game.HeldByProteus(collection, mod)))
            {
                Say("held", string.Format(ProteusLoc.Localize("Parts.Wear.Held.Fmt",
                    "{0} is holding this mod's settings, so this size wasn't switched on."), game.HolderOf(collection, mod)));
                return Done(false);
            }
            var groups = StudioWearPlan.GroupsOf(PenumbraModMeta.TryReadGroups(modRoot) ?? []);
            var own = BodyRetargetWriter.ReadRecord(modRoot)?.OwnGroups ?? [];
            StudioWearPlan.Switch Plan(IReadOnlyDictionary<string, List<string>>? ticked)
                => StudioWearPlan.Choose(row, groups, redirects, own, ticked);

            // First: a mod is not switched on, with all its other pieces, for an option that cannot be.
            if (Plan(settings?.Options).Unclear)
            {
                Say("option-unclear", string.Format(ProteusLoc.Localize("Parts.Wear.Unclear.Fmt",
                    "\"{0}\" can't be switched on from here; pick it in Penumbra."), row.Source));
                return Done(false);
            }
            if (!on)
            {
                if (!game.Enable(collection, mod)) return Refused();
                switched = true;
                Say("mod-on", ProteusLoc.Localize("Parts.Wear.ModOn", "This mod was off in Penumbra; it's on now."));
                settings = game.Settings(collection, mod);
            }

            foreach (var change in Plan(held ? game.TickedBeneath(collection, mod) : settings?.Options).Changes)
            {
                if (!game.SetOption(collection, mod, change.Group, change.Options)) return Refused();
                switched = true;
                codes.Add("option");
            }
            if (held)
                foreach (var change in Plan(settings?.Options).Changes)
                {
                    if (!game.ChangeHold(collection, mod, change.Group, change.Options)) return Refused();
                    switched = true;
                    codes.Add("hold");
                }
        }

        bool worn = StudioWearPlan.IsWorn(row.GamePath, game.DrawnModels());
        if (switched && (worn || !published || StudioWearPlan.GearOf(row.GamePath) == null)) game.Redraw();
        if (!published) return Done(false);

        if (!Showing())
        {
            string? winner = WinnerOf(modRoot, game.Resolve(row.GamePath));
            if (winner == null || string.Equals(winner, mod, StringComparison.OrdinalIgnoreCase))
                Say("other-option", ProteusLoc.Localize("Parts.Wear.OtherOption",
                    "Another option of this mod changes the same piece, so this size isn't showing."));
            else if (string.Equals(winner, SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase))
                Say("own-output", ProteusLoc.Localize("Parts.Wear.OwnOutput",
                    "This size is on, but Proteus is drawing its own version of this piece for your overlays or settings."));
            else
                Say("other-mod", string.Format(ProteusLoc.Localize("Parts.Wear.OtherMod.Fmt",
                    "\"{0}\" also changes this piece and has a higher priority in Penumbra, so this size isn't showing."), winner));
            return Done(false);
        }
        if (worn) return Done(true);
        if (StudioWearPlan.GearOf(row.GamePath) is not { } gear)
        {
            // A weapon, or anything else no slot of the character's names.
            if (ContentSlot.Parse(row.GamePath) == null) return Done(true);
            Say("not-worn", ProteusLoc.Localize("Parts.Wear.NotWorn",
                "This is on, but your character doesn't use this hairstyle, face, tail or ears, so nothing looks different."));
            return Done(true);
        }

        if (game.CarrierIn(gear.Slot))
        {
            Say("carrier-slot", ProteusLoc.Localize("Parts.Wear.CarrierSlot",
                "This size is on, but an overlay is using that gear slot, so nothing was put on."));
            return Done(true);
        }
        if (game.Items(gear.Label, gear.Set) is not { } items)
        {
            Say("items-loading", ProteusLoc.Localize("Parts.Wear.ItemsLoading", "Still reading the game's items; pick it again in a moment to put it on."));
            return Done(true);
        }
        if (game.Player() is not { } player || StudioWearPlan.ItemFor(items, player.Race, player.Male) is not { } item)
        {
            Say(items.Count == 0 ? "no-item" : "not-wearable", ProteusLoc.Localize("Parts.Wear.NoItem",
                "This size is on, but no item your character can wear uses this model."));
            return Done(true);
        }
        string? refusal = (equip ?? game.Equip)(gear.Slot, item.Row);
        if (refusal == null)
            Say("equipped", string.Format(ProteusLoc.Localize("Parts.Wear.Equipped.Fmt", "Put on {0} to show it."), item.Name));
        else
            Say("not-equipped:" + refusal, string.Format(ProteusLoc.Localize("Parts.Wear.NotEquipped.Fmt",
                "This size is on, but Glamourer couldn't put on {0}."), item.Name));
        return Done(true);

        Result Refused()
        {
            Say("refused", ProteusLoc.Localize("Parts.Wear.Refused", "Penumbra didn't accept the change, so this size wasn't switched on."));
            return Done(false);
        }
    }

    private static bool ChangesRaces(string modRoot, int set)
        => (PenumbraModMeta.TryReadGroups(modRoot) ?? []).Any(g => StudioWearPlan.ChangesRaces(g.Group, set))
           || PenumbraModMeta.TryReadDefaultData(modRoot) is { } data
              && data.Manipulations.OfType<System.Text.Json.JsonElement>().Any(m => StudioWearPlan.ChangesRaces(m, set));

    /// <summary>The mod folder a drawn file is in, beside this mod's; null when it is the game's own or elsewhere.</summary>
    private static string? WinnerOf(string modRoot, string? drawn)
        => drawn != null && Path.IsPathRooted(drawn) && Path.GetDirectoryName(modRoot.TrimEnd('/', '\\')) is { } mods
           && HatCompatService.InMods(drawn, mods, out string root, out _) ? Path.GetFileName(root) : null;
}

/// <summary><see cref="IStudioWearGame"/> over the real bridges.</summary>
internal sealed class StudioWearGame(PenumbraBridge penumbra, GlamourerBridge glamourer, DesignBindingService designs,
                                     CompositorService compositor, AutoRefitWatcher autoRefit, WearableItems items,
                                     Dalamud.Plugin.Services.IObjectTable objects, Func<string, bool> gameHas) : IStudioWearGame
{
    private static bool Ok(PenumbraApiEc? ec) => ec is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged;

    public Guid? Collection() => penumbra.GetPlayerCollectionId();
    public PenumbraBridge.ModSettingsSnapshot? Settings(Guid c, string mod) => penumbra.GetModSettingsSnapshot(c, mod);
    public IReadOnlyDictionary<string, List<string>>? TickedBeneath(Guid c, string mod)
        => AutoRefitWatcher.OptionsOf(penumbra.GetCollectionModSettings(c, ignoreTemporary: true), mod);
    public bool HeldByProteus(Guid c, string mod) => designs.HeldSelection(c, mod, "") != null;
    public string HolderOf(Guid c, string mod)
        => HeldByProteus(c, mod) ? "Proteus" : penumbra.QueryTemporaryModSettings(c, mod) is { Source.Length: > 0 } h ? h.Source : "?";
    public bool Enable(Guid c, string mod) => Ok(penumbra.SetModEnabled(c, mod, true));
    public bool SetOption(Guid c, string mod, string group, IReadOnlyList<string> options) => Ok(penumbra.SetModOption(c, mod, group, options));
    public bool ChangeHold(Guid c, string mod, string group, IReadOnlyList<string> options)
        => Ok(designs.ChangeHeldOption(c, mod, group, options));
    public string? Resolve(string gamePath) => penumbra.ResolvePlayer(gamePath);
    public IEnumerable<string> DrawnModels() => penumbra.GetActivePlayerModelPaths() ?? [];
    public bool GameHas(string gamePath) => gameHas(gamePath);
    public IReadOnlyList<StudioWearPlan.Item>? Items(string slotLabel, int set) => items.For(slotLabel, set);
    public (int Race, bool Male)? Player()
        => objects.LocalPlayer is Dalamud.Game.ClientState.Objects.Types.ICharacter { Customize: { Length: > 1 } look }
            ? (look[0], look[1] == 0)
            : null;
    public bool CarrierIn(string slot) => compositor.InjectedCarrierSlots.Contains(slot, StringComparer.OrdinalIgnoreCase);
    public string? Equip(string slot, ulong item)
        => glamourer.SetGearItem(slot, item, 0, 0) is { } ec
            ? ec == Glamourer.Api.Enums.GlamourerApiEc.Success ? null : ec.ToString()
            : "unavailable";
    public void LeaveAsChosen(string mod) => autoRefit.LeaveAsChosen(mod);
    public void Redraw() => compositor.RedrawForChangedModel("Studio pick");
}
