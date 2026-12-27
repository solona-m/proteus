using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Where gear bindings are wired in, pinned by reading the source: <c>GearBindingService</c>'s Dalamud side cannot be built
/// in a test. The decisions themselves are unit-tested (planner, engine, tick). Textual and deliberately so: change these
/// with the code.
/// </summary>
public class GearBindingWiringTests
{
    private static string RepoDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepoDir(), "Proteus", relative));

    /// <summary>The body of the first block whose header contains <paramref name="signature"/>, braces matched.</summary>
    internal static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    /// <summary>Every call to <paramref name="callee"/> in <paramref name="body"/>, its arguments included.</summary>
    internal static string[] Calls(string body, string callee)
        => Regex.Matches(body, @"(?<![\w])" + Regex.Escape(callee) + @"\((?>[^()]+|\((?<d>)|\)(?<-d>))*(?(d)(?!))\)")
                .Select(m => m.Value).ToArray();

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Design_restore_still_uses_PriorityWriteCheck()
    {
        var design = Source("Services/DesignBindingService.cs");
        Assert.Single(Calls(Method(design, "private bool PriorityAccepted("), "PriorityWriteCheck.Accepted"));
        Assert.Single(Calls(Method(design, "private List<string> VerifyPriorityWrites("), "PriorityWriteCheck.Verify"));
        Assert.DoesNotContain("record struct PriorityWrite", design);
        // The log text design restores print is unchanged.
        Assert.Contains("priorities set: {0}", design);
        Assert.Contains("old value — the collection in use may be a temporary one", design);
    }

    private static string Service() => Source("Services/GearBindingService.cs");
    private static string Tick() => Source("Services/GearBindingTick.cs");
    private static string Engine() => Source("Services/GearBindingEngine.cs");
    private static int Idx(string s, string what) { int i = s.IndexOf(what, StringComparison.Ordinal); return i < 0 ? int.MaxValue : i; }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-3")]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Service_yields_on_PresetsSuperseded_and_arms_absorb_only_while_on()
    {
        var svc = Service();
        Assert.Contains("designs.PresetsSuperseded             += OnPresetsSuperseded;", svc);
        Assert.Contains("designs.PresetsSuperseded             -= OnPresetsSuperseded;", svc);
        Assert.Contains("framework.RunOnFrameworkThread(() => tick.OnTakeover(Now))", svc);
        var take = Method(Tick(), "public void OnTakeover(long now)");
        // The yield runs first and always; the absorb latch only while on and not held.
        Assert.True(take.IndexOf("engine.YieldToDesign();", StringComparison.Ordinal)
                    < take.IndexOf("if (host.FeatureOn && Mode != GearTickMode.Held)", StringComparison.Ordinal));
        Assert.Contains("ArmAbsorb(\"absorbed-design\");", take);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-29")]
    [Trait("Plan", "EDGE-gear-bindings-7")]
    public void Settle_waits_for_boot_restore()
    {
        Assert.Contains("bool IGearTickHost.BootRestoreArmed => designs.BootRestoreArmed;", Service());
        // Tick returns on boot restore before it calls Settle, the only place that reads Glamourer.
        var tick = Method(Tick(), "public void Tick(long now)");
        int boot = tick.IndexOf("if (host.BootRestoreArmed || !host.PlayerPresent) return;", StringComparison.Ordinal);
        Assert.True(boot > 0);
        Assert.True(boot < tick.IndexOf("Settle(now);", StringComparison.Ordinal));
        Assert.DoesNotContain("host.ReadState()", tick);
        Assert.Contains("host.ReadState()", Method(Tick(), "private void Settle(long now)"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-37")]
    public void Service_subscribes_to_Logout()
    {
        var svc = Service();
        Assert.Contains("Plugin.ClientState.Logout             += OnLogout;", svc);
        Assert.Contains("Plugin.ClientState.Logout             -= OnLogout;", svc);
        Assert.Contains("framework.RunOnFrameworkThread(() => tick.OnLogout(Now))", svc);
        Assert.Contains("engine.ForgetAll(\"logout\");", Method(Tick(), "public void OnLogout(long now)"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-35")]
    public void Tick_reads_MsSinceForeignReapply_and_AutomationPairWindowMs()
    {
        var svc = Service();
        Assert.Contains("long IGearTickHost.MsSinceForeignReapply => glamourer.MsSinceForeignReapply;", svc);
        Assert.Contains("new GearBindingTick(engine, this, log, DesignBindingService.AutomationPairWindowMs)", svc);
        Assert.Contains("GearBindingPlanner.SettleDue(now, DueAt, host.MsSinceForeignReapply, heldSince, automationWindowMs)",
            Method(Tick(), "public void Tick(long now)"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-30")]
    public void FeatureOn_ignores_DesignBindingEnabled()
    {
        var on = Service().Split('\n').Single(l => l.Contains("public bool FeatureOn =>", StringComparison.Ordinal));
        Assert.Contains("config.PluginEnabled", on);
        Assert.Contains("config.GearBindingEnabled", on);
        Assert.DoesNotContain("DesignBindingEnabled", on);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-15")]
    public void Null_state_abstains()
    {
        var tick = Method(Tick(), "private void Settle(long now)");
        int read = tick.IndexOf("var state = host.ReadState();", StringComparison.Ordinal);
        int abstain = tick.IndexOf("if (state == null)", read, StringComparison.Ordinal);
        int worn = tick.IndexOf("GearBindingPlanner.ReadWorn(", StringComparison.Ordinal);
        Assert.True(read > 0 && abstain > read && worn > abstain);
        // Between the null check and the read of what is worn, nothing reaches the engine.
        Assert.DoesNotContain("engine.", tick[abstain..worn]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-55")]
    public void ReadWorn_and_popup_use_GlamourerItemIds_IsEmpty()
    {
        Assert.Contains("GlamourerItemIds.IsEmpty(id)", Method(Source("Services/GearBindingPlanner.cs"), "ReadWorn("));
        Assert.Contains("GlamourerItemIds.IsEmpty(id)", Method(Source("Services/GearBindingsView.cs"), "public static PopupModel Popup("));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-9")]
    public void ModMoveService_order_has_gearBindings_after_bindings()
    {
        var order = Proteus.Services.ModMoveService.Order.ToList();
        Assert.Equal(order.IndexOf("bindings") + 1, order.IndexOf("gearBindings"));
        Assert.True(order.IndexOf("gearBindings") < order.IndexOf("compositor"));
        Assert.Contains("[\"gearBindings\"] = () => gearBindings.MoveMod(oldDir, newDir)", Source("Services/ModMoveService.cs"));
        Assert.Contains("public void MoveMod(string oldDir, string newDir) => engine.MoveMod(oldDir, newDir);", Service());
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Equip_redraw_and_finalize_all_rearm_the_settle()
    {
        var svc = Service();
        Assert.Contains("glamourer.LocalPlayerEquipmentChanged += OnTrigger;", svc);
        Assert.Contains("glamourer.LocalPlayerStateChanged     += OnTrigger;", svc);
        Assert.Contains("glamourer.LocalPlayerStateFinalized   += OnFinalized;", svc);
        Assert.Contains("penumbra.LocalPlayerRedrawn           += OnTrigger;", svc);
        Assert.Contains("private void OnTrigger() => tick.Trigger(Now);", svc);
        Assert.Contains("private void OnFinalized(StateFinalizationType _) => tick.Trigger(Now);", svc);
        Assert.Contains("framework.Update                      += OnFrameworkUpdate;", svc);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-23")]
    public void Writes_inside_SuppressModSettingEvents()
    {
        var engine = Engine();
        // Every public operation that reaches Take or the release walk opens the suppression scope before it does.
        string[] writers = ["public bool ApplyPlan(", "public bool ApplyNow(", "public bool Recapture(", "public ReleaseReport SettleRelease("];
        foreach (var op in writers)
        {
            var body = Method(engine, op);
            int scope = body.IndexOf("port.SuppressModSettingEvents()", StringComparison.Ordinal);
            int write = Math.Min(Idx(body, "Take(mu"), Math.Min(Idx(body, "ReleaseOrphans(mu)"), Idx(body, "Apply(mu")));
            Assert.True(scope > 0 && scope < write, op);
        }
        // No other public operation reaches a write.
        foreach (var m in Regex.Matches(engine, @"\n    public [^\n=]*\(").Select(m => m.Value.Trim()))
        {
            if (writers.Any(w => m.StartsWith(w, StringComparison.Ordinal))) continue;
            int at = engine.IndexOf(m, StringComparison.Ordinal);
            int open = engine.IndexOf('{', at), semi = engine.IndexOf(';', at);
            if (semi >= 0 && semi < open) continue;   // expression-bodied: no write
            var body = Method(engine, m);
            Assert.DoesNotContain("Take(mu", body);
            Assert.DoesNotContain("End(mu", body);
            Assert.DoesNotContain("port.Set", body);
            if (!m.StartsWith("public ReleaseReport SettleRelease(", StringComparison.Ordinal))
                Assert.DoesNotContain("ReleaseOrphans(mu)", body);
        }
        Assert.Contains("public IDisposable SuppressModSettingEvents() => s.compositor.SuppressModSettingEvents();", Service());
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Engine_writes_bindings_only_through_Take_and_releases_only_through_ReleaseOrphans()
    {
        var engine = Engine();
        var take = Method(engine, "private GearWriteOutcome Take(");
        var original = Method(engine, "private GearWriteOutcome WriteOriginal(");
        var off = Method(engine, "private GearWriteOutcome SwitchOff(");
        Assert.Single(Regex.Matches(off, @"port\.Set\w+\("));
        string rest = engine.Replace(take, "").Replace(original, "").Replace(off, "");
        foreach (var write in new[] { "port.SetEnabled(", "port.SetPriority(", "port.SetOptions(", "port.SetInherited(" })
            Assert.DoesNotContain(write, rest);
        // WriteOriginal is reached only through the release walk.
        var callers = Calls(rest, "WriteOriginal");
        Assert.NotEmpty(callers);
        var release = Method(engine, "private void ReleaseOrphans(");
        Assert.Contains("WriteOriginal(mu, mod, e, live)", release);
        // So is SwitchOff.
        Assert.Contains("SwitchOff(mu, mod, live)", release);
        Assert.DoesNotContain("SwitchOff(mu", rest.Replace(release, ""));
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-7")]
    public void RedrawModels_is_gated_on_auto_redraw()
    {
        var redraw = Method(Service(), "public void RedrawModels(");
        Assert.Contains("bool redraw = s.compositor.AutoRedrawOn;", redraw);
        Assert.Contains("if (redraw) s.compositor.RedrawForChangedModel(cause);", redraw);
        Assert.Single(Calls(redraw, "s.compositor.RedrawForChangedModel"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    public void Take_feeds_PlanOptionWrites_result_to_port_and_TakeValue()
    {
        var take = Method(Engine(), "private GearWriteOutcome Take(");
        Assert.Single(Calls(take, "PresetService.PlanOptionWrites"));
        Assert.Contains("foreach (var (g, sel) in plan.Writes) writes.Add((GearBindingPlanner.GroupSpelling(g, catalogue, live.Options), sel));", take);
        Assert.Contains("GearBindingPlanner.TakeValue(captured, writes,", take);
        Assert.Contains("GearBindingPlanner.GroupSpelling(g, catalogue, live.Options)", Method(Engine(), "private GearWriteOutcome WriteOriginal("));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_and_Update_consult_Gate_and_off_bind_is_store_only()
    {
        var actions = Source("Services/GearBindingActions.cs");
        Assert.Contains("=> GearBindingPlanner.Gate(featureOn, worn) == RowGate.Allowed && engine.ApplyNow(key);", actions);
        var update = Method(actions, "public static bool Update(");
        Assert.True(Idx(update, "GearBindingPlanner.Gate(") < Idx(update, "engine."));
        Assert.Contains("ReplaceStored", Method(actions, "public static void Bind("));
        var svc = Service();
        Assert.Contains("GearBindingActions.ApplyNow(engine, FeatureOn,", svc);
        Assert.Contains("GearBindingActions.Update(engine, FeatureOn,", svc);
        Assert.Contains("GearBindingActions.Bind(engine, FeatureOn, tick.IsWorn(binding.Key), binding)", svc);
        Assert.Contains("GearBindingActions.Bind(engine, featureOn(), tick.IsWorn(binding.Key), binding)", Source("Services/GearBindingHarness.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-11")]
    public void ColorEditor_and_ModsTab_consult_gear_binding()
    {
        var editor = Source("Gui/StatusWindow.cs");
        int gear = editor.IndexOf("if (editRouter.IsGearBindingDriven(entry.ModDirectory))", StringComparison.Ordinal);
        int design = editor.IndexOf("else if (designBindings.IsOverrideActiveFor(entry.ModDirectory))", StringComparison.Ordinal);
        Assert.True(gear > 0 && design > gear);
        Assert.Contains("Strings.ColorPanel.EditingGearBindingFmt", editor);
        var mods = Source("Gui/ModsTab.cs");
        Assert.Contains("GearBindingsView.ModsTabColourTip(presets.Overrides.Governs(entry.ModDirectory),", mods);
        Assert.Contains("gearBindings.IsOverrideActiveFor(entry.ModDirectory), designBindings.IsOverrideActiveFor(entry.ModDirectory));", mods);
        Assert.Contains("gearDriven ? ms.ColorsGearBindingDrivenTip : ms.ColorsBindingDrivenTip", mods);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-28")]
    public void ItemNames_ById_builds_off_the_framework_thread()
    {
        var byId = Method(Source("Services/ItemNames.cs"), "public static ItemNameIndex ById(");
        Assert.Contains("Task.Run(", byId);
        Assert.Contains("Names  = ItemNames.ById(Plugin.DataManager, log);", Service());
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Actor_host_owned_bindings_read_live_worn_state_and_keep_old_writes_gated()
    {
        var svc = Service();
        Assert.Contains("public bool ActorHostOwned => config.PluginEnabled && config.GearBindingEnabled && compositor.ActorHostLocalOwned;", svc);

        var section = Source("Gui/GearBindingsSection.cs");
        // The old tick clears its worn baseline when FeatureOn is false, so the read-only marker must read Glamourer live.
        Assert.Contains("if (gear.ReadWornNow() is { } worn) _liveWorn = worn;", section);
        Assert.Contains("GearBindingsView.IsWornIn(liveWorn, key)", section);
        Assert.Contains("GearBindingsView.Rows(bindings, featureOn, isWorn, gear.IsOverridesOnly,", section);
        Assert.Contains("_filter, c, s, actorHostOwned);", section);
        Assert.Contains("GearBindingPlanner.Gate(featureOn, equipped)", Source("Services/GearBindingsView.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-actor-host-footer")]
    public void Original_footer_shows_the_local_actor_host_result_while_actor_host_owns_local()
    {
        var window = Source("Gui/StatusWindow.cs");
        Assert.Contains("compositor.ActorHostLocalOwned && actorHostPublisher.LastLocalResult is { } actorResult", window);
        Assert.Contains("ActorHostResultText(actorResult, f, DateTime.UtcNow)", window);
        Assert.Contains("statusWindow = new StatusWindow(compositor, actorHostPublisher, discovery,", Source("Plugin.cs"));
        Assert.Contains("Footer.LastActorHost.Fmt", Source("Localization/Strings.cs"));
    }
}
