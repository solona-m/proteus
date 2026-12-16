using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Proteus.TestHarness;

/// <summary>
/// The gear-binding routes (D16): read the engine's state, and the session toggle override and session-only bindings. Each
/// change is recorded first and put back at put-back; none writes the saved binding store. Bodies are checked off the
/// framework thread.
/// </summary>
internal sealed partial class HarnessRouter
{
    private async Task<HarnessResponse> GearBindingsView(HarnessRequest request)
    {
        if (request.Query.Keys.FirstOrDefault(k => k != "names") is { } unknown)
            return HarnessResponse.Error(400, "invalid-field", $"unknown query parameter {unknown}");
        bool withNames = false;
        if (request.Query.TryGetValue("names", out var n))
        {
            if (n != "1") return HarnessResponse.Error(400, "invalid-field", "names must be 1");
            withNames = true;
        }
        var result = await OnFramework(() =>
        {
            if (Game.PlayerPresent() && Game.GlamourerState() == null)
                return ChangeResult.Fail(503, "glamourer-unavailable", "Glamourer's state cannot be read");
            return ChangeResult.Ok(Game.GearBindingView(withNames, changes.Scrub));
        });
        return Answer(result);
    }

    private async Task<HarnessResponse> GearBindingAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "enabled", "bind", "unbind");
        if (bad != null) return bad;
        int given = new[] { "enabled", "bind", "unbind" }.Count(k => body.TryGetProperty(k, out _));
        if (given != 1) return HarnessResponse.Error(400, "invalid-field", "give exactly one of enabled, bind or unbind");

        if (body.TryGetProperty("enabled", out var en))
        {
            if (en.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "enabled must be true or false");
            bool enabled = en.GetBoolean();
            return Answer(await OnFramework(() =>
                changes.GearGate(jobs.Busy) ?? changes.Bindings.GearSet(enabled)));
        }

        if (body.TryGetProperty("unbind", out var ub))
        {
            if (ub.ValueKind != JsonValueKind.String || HarnessGear.Canonical(ub.GetString()) is not { } uslot)
                return HarnessResponse.Error(400, "invalid-field", $"unbind must be one of {string.Join(", ", HarnessGear.Slots)}");
            return Answer(await OnFramework(() =>
                changes.GearGate(jobs.Busy) ?? changes.Bindings.GearUnbind(uslot)));
        }

        var bind = body.GetProperty("bind");
        if (bind.ValueKind != JsonValueKind.Object) return HarnessResponse.Error(400, "invalid-field", "bind must be an object");
        foreach (var p in bind.EnumerateObject())
            if (p.Name is not ("slot" or "mods" or "switchOffOthers"))
                return HarnessResponse.Error(400, "invalid-field", $"unknown field bind.{p.Name}");
        if (!bind.TryGetProperty("slot", out var sl) || sl.ValueKind != JsonValueKind.String
            || HarnessGear.Canonical(sl.GetString()) is not { } slot)
            return HarnessResponse.Error(400, "invalid-field", $"bind.slot must be one of {string.Join(", ", HarnessGear.Slots)}");
        var mods = new List<string>();
        if (bind.TryGetProperty("mods", out var ms))
        {
            if (ms.ValueKind != JsonValueKind.Array) return HarnessResponse.Error(400, "invalid-field", "bind.mods must be a list of mod folders");
            foreach (var m in ms.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.String || m.GetString() is not { Length: > 0 } dir || !ModBackup.SafeModDir(dir))
                    return HarnessResponse.Error(400, "invalid-field", "each of bind.mods must be a plain mod folder name");
                if (!mods.Contains(dir, StringComparer.OrdinalIgnoreCase)) mods.Add(dir);
            }
        }
        bool switchOff = false;
        if (bind.TryGetProperty("switchOffOthers", out var so))
        {
            if (so.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "bind.switchOffOthers must be true or false");
            switchOff = so.GetBoolean();
        }
        if (mods.Count == 0 && !switchOff)
            return HarnessResponse.Error(400, "invalid-field", "bind needs a mod, or switchOffOthers: true");

        return Answer(await OnFramework(() =>
        {
            if (changes.GearGate(jobs.Busy) is { } refused) return refused;
            // The folders in Penumbra's own spelling, as FindMod reads them.
            var dirs = new List<string>();
            foreach (var m in mods)
            {
                var (dir, _, error) = FindMod(m);
                if (error != null) return error;
                dirs.Add(dir!);
            }
            return changes.Bindings.GearBind(slot, dirs, switchOff);
        }));
    }
}
