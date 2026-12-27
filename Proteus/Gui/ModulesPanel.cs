using System;
using Dalamud.Bindings.ImGui;
using Proteus.Localization;

namespace Proteus.Gui;

/// <summary>Experimental local-fork Settings card. M6: the old read-only module toggles are retired from the UI; the card
/// shows the single unified "All-scene character binding optimization" switch (actor-host auto publish + local takeover +
/// player-current-collection targets; old local second-skin/gear/design binding are suppressed while it is ON).</summary>
internal sealed class ModulesPanel
{
    private readonly Configuration config;

    public ModulesPanel(Configuration config)
    {
        this.config = config;
    }

    public void Draw()
    {
        var auto = config.ActorHostAutoPublish;
        if (ImGui.Checkbox(ProteusLoc.Localize("Modules.ActorPublish.Name", "All-scene character binding optimization") + "##actorscene-unified", ref auto))
        {
            config.ActorHostAutoPublish = auto;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ProteusLoc.Localize("Modules.ActorPublish.Description",
                "M6 unified mode: ON lets actor-host publish every eligible actor (non-local actors, the local player "
              + "index 0, and actors in the player's current collection) and suppresses the old local second-skin, "
              + "gear-binding and design-binding writes while it owns the player. OFF (or disabling/unloading the plugin) "
              + "rolls actor-host back first, then restores the old local path/bindings. Remembered across reloads "
              + "(default OFF). Supervisor must stay unloaded. Current coverage is the Cosmic e6252/Bibo first slice; "
              + "writes only in-memory temporary collections, never persistent Penumbra settings."));
    }
}
