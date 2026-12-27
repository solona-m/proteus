using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>
/// A body mod of its own for a part other than the garment's own — a long dress's legs onto another body than its chest
/// (see <see cref="StudioPartBodies"/>). Kept for the open garment and the body picked above it; not remembered past
/// them.
/// </summary>
internal sealed partial class BodyRetargetPanel
{
    /// <summary>The body mod each part with one of its own goes onto, by slot. A part not here goes onto <see cref="bodyDir"/>.</summary>
    private Dictionary<string, string> partBodies = new(StringComparer.Ordinal);

    /// <summary>What has been typed into each part's body dropdown's search box.</summary>
    private readonly Dictionary<string, string> partBodyFilters = new(StringComparer.Ordinal);

    /// <summary>Whether part bodies can be used for the garment as laid out now (see <see cref="StudioPartBodies.Offered"/>).</summary>
    private bool PartsOffered(in RetargetContext ctx) => StudioPartBodies.Offered(Layout(ctx), active?.Explicit == true);

    /// <summary>
    /// The body a part's sizes are of: the one place it is looked up, so a part's sizes are never read against another
    /// body's files. The body kept for it, set aside or not — a part set aside sits out of the refit instead (see
    /// <see cref="Chosen"/>), so its sizes stay its own body's. The garment's own part never has one (see
    /// <see cref="DropPrimaryPartBody"/>).
    /// </summary>
    private StudioPartBodies.Target PartTarget(string slot)
        => StudioPartBodies.Resolve(slot, bodyDir, Onto, partBodies, CachedCatalog);

    /// <summary>Whether a part's own body can be read now; a part whose body cannot sits out (see
    /// <see cref="StudioPartBodies.SitsOut"/>).</summary>
    private bool PartBodyReadable(string dir) => CachedCatalog(dir) != null;

    /// <summary>A part's sizes to refit onto, from its body, at the garment's race.</summary>
    private IReadOnlyList<BodyOption> PartOptions(string slot) => PartTarget(slot).Catalog?.For(slot, race) ?? [];

    /// <summary>
    /// The rows changed so that a part with a body of its own became the garment's own part (a shoe keeping its feet is
    /// laid out by its legs): that part goes onto the body picked above, so its own body goes, with the sizes of it.
    /// </summary>
    private void DropPrimaryPartBody(string primary)
    {
        if (!StudioPartBodies.DropsForPrimary(partBodies, primary)) return;
        partBodies.Remove(primary);
        to.Remove(primary);
        foreach (string key in refusals.Keys.Where(k => k.StartsWith(primary + ">", StringComparison.Ordinal)).ToList())
            refusals.Remove(key);
    }

    /// <summary>The part bodies in force, for the plan's key: none while they are set aside.</summary>
    private IReadOnlyDictionary<string, string> EffectiveParts(in RetargetContext ctx)
        => StudioPartBodies.Effective(partBodies, PartsOffered(ctx));

    /// <summary>
    /// A part's "Refit onto body" dropdown, between its "Made for" and "Refit onto": the body picked above until another
    /// is picked here. Under it, what that body lacks, and a warning when it is across the Rue line from the one above.
    /// </summary>
    private void DrawSlotBody(in RetargetContext ctx, string slot)
    {
        var ps = Strings.Parts;
        ImGui.TextUnformatted(ps.RetargetToBody);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.RetargetPartBodyTip);
        string filter = partBodyFilters.GetValueOrDefault(slot, "");
        string? current = partBodies.GetValueOrDefault(slot);
        if (DrawBodyCombo("##retargetPartBody" + slot, current, ref filter,
                          sameAsMain: string.Format(ps.RetargetPartBodySameFmt, BodyName(bodyDir))) is { } picked)
            PickPartBody(ctx, slot, picked);
        partBodyFilters[slot] = filter;

        if (partBodies.GetValueOrDefault(slot) is not { } own) return;
        var target = PartTarget(slot);
        if (target.Catalog?.For(slot, race).Count is not > 0)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Warn))
                ImGui.TextWrapped(string.Format(ps.RetargetNoSlotInBodyFmt, BodyName(own), SlotName(slot)));
        }
        else if (bodyDir != null && StudioPartBodies.RueApart(bodyDir, BodyName(bodyDir), own, BodyName(own)))
        {
            bool mainRue = AutoRefitTargets.IsRue(bodyDir, BodyName(bodyDir));
            using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Warn))
                ImGui.TextWrapped(string.Format(ps.RetargetPartBodyRueApartFmt,
                                                mainRue ? BodyName(bodyDir) : BodyName(own),
                                                mainRue ? BodyName(own) : BodyName(bodyDir)));
        }
    }

    /// <summary>
    /// A body picked for one part: its sizes go — they were the old body's — and the size worn in the new one is put in
    /// their place, as a part put in use gets the size worn (see <see cref="DrawSlotFrom"/>).
    /// </summary>
    private void PickPartBody(in RetargetContext ctx, string slot, string dir)
    {
        if (StudioPartBodies.Override(bodyDir, dir) is { } own) partBodies[slot] = own;
        else partBodies.Remove(slot);
        to.Remove(slot);
        wornCache.Invalidate(slot);
        foreach (string key in refusals.Keys.Where(k => k.StartsWith(slot + ">", StringComparison.Ordinal)).ToList())
            refusals.Remove(key);
        if (PartTarget(slot).Catalog is { } snapshot && WornOption(snapshot, slot, PartTarget(slot).Dir) is { } worn)
            to[slot] = [worn];
        log.Information("[Proteus] retarget: {0} refitted onto {1}", slot, partBodies.GetValueOrDefault(slot) ?? bodyDir ?? "");
        DropPlan(ctx);
        StartValidate(slot);
    }

    /// <summary>
    /// Under a part set to a body of its own that cannot be used now: why it sits out, and that it comes back.
    /// </summary>
    private bool DrawSetAside(in RetargetContext ctx, string slot)
    {
        if (!StudioPartBodies.SetAside(slot, partBodies, PartsOffered(ctx))) return false;
        ImGui.TextDisabled(string.Format(Strings.Parts.RetargetPartBodySetAsideFmt, BodyName(partBodies[slot])));
        ImGui.Spacing();
        return true;
    }

    /// <summary>
    /// Whether a garment kept on the body it was made for holds Preview: still being checked (no note: Preview is busy),
    /// or held under <see cref="Slot"/> with <see cref="Why"/>; neither when it is not held.
    /// </summary>
    private readonly record struct KeptOnOwnHold(bool Checking, string? Slot, string? Why)
    {
        public static readonly KeptOnOwnHold None = new(false, null, null);
        public static readonly KeptOnOwnHold Pending = new(true, null, null);
    }

    /// <summary>The skin claims of the parts moved off a garment kept on its own body, worked out off this thread.</summary>
    private readonly KeptOnOwnClaimCache claimCache = new();

    /// <summary>
    /// Starts the skin check (<see cref="KeptOnOwnSkin.Claim"/>) of every part moved onto another body while the
    /// garment stays on the body it was made for: once a key, each "made for" file read off this thread. Only in that
    /// shape: a garment moved off its own body starts none, and its old checks are dropped. Called before Preview's
    /// busy is worked out, so a check started this frame already counts; once a frame is enough.
    /// </summary>
    private void EnsureSkinClaims(in RetargetContext ctx)
    {
        var inputs = Inputs(ctx);
        if (!string.Equals(SourceDir, bodyDir, StringComparison.OrdinalIgnoreCase) || SourceCatalog is not { } sources
            || !from.TryGetValue(inputs.Primary, out var leadFrom))
        {
            claimCache.Need([]);   // none wanted: every old check dropped
            return;
        }
        string garmentKey = GarmentKey(ctx);
        byte[] garmentBytes = ctx.GarmentBytes;
        var wanted = inputs.Shared.Where(p => !string.Equals(PartTarget(p.Slot).Dir, bodyDir, StringComparison.OrdinalIgnoreCase))
                           .Select(p => (Key: new KeptOnOwnClaimCache.ClaimKey(garmentKey, garmentBytes, bodyDir, leadFrom.Rel, p.From.Rel), p.Slot,
                                         LeadPath: sources.PathOf(leadFrom), PartPath: sources.PathOf(p.From)))
                           .ToList();
        var need = claimCache.Need(wanted.Select(w => w.Key)).ToHashSet();
        // A failed check holds Preview with the not-yet note; its reason (English, maybe a local path) goes to the log only,
        // once (exports scrub local paths).
        foreach (var (failed, error) in claimCache.NewFailures())
            log.Warning("[Proteus] retarget: skin check of {0} made for {1} and {2} of {3} failed: {4}", ctx.ModelRel,
                        failed.LeadFromRel, failed.PartFromRel, failed.BodyDir ?? "(no body)", error);
        if (need.Count == 0) return;
        string primary = inputs.Primary;
        foreach (var (key, slot, leadPath, partPath) in wanted.Where(w => need.Contains(w.Key)))
            claimCache.Start(key, Task.Run(() => KeptOnOwnSkin.Claim(garmentBytes, primary, File.ReadAllBytes(leadPath), slot,
                                                                     File.ReadAllBytes(partPath))));
    }

    /// <summary>
    /// Whether Preview is held because the garment's own part stays on the body it was made for while another part goes
    /// onto another body, and why (see <see cref="StudioPartBodies.HeldPart"/>).
    /// </summary>
    private KeptOnOwnHold KeptOnOwnWhy(in RetargetContext ctx)
    {
        // A garment moved off its own body is refitted as it always was: no check, never busy for one, never held here.
        if (!string.Equals(SourceDir, bodyDir, StringComparison.OrdinalIgnoreCase)) return KeptOnOwnHold.None;
        EnsureSkinClaims(ctx);
        var inputs = Inputs(ctx);
        if (!from.TryGetValue(inputs.Primary, out var leadFrom)) return KeptOnOwnHold.None;
        string garmentKey = GarmentKey(ctx);
        byte[] garmentBytes = ctx.GarmentBytes;
        var parts = new List<(string Slot, string? Dir)>();
        var claims = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in inputs.Shared)
        {
            string? dir = PartTarget(part.Slot).Dir;
            parts.Add((part.Slot, dir));
            if (string.Equals(dir, bodyDir, StringComparison.OrdinalIgnoreCase)) continue;
            var answer = claimCache.Answer(new KeptOnOwnClaimCache.ClaimKey(garmentKey, garmentBytes, bodyDir, leadFrom.Rel, part.From.Rel));
            if (answer == null) return KeptOnOwnHold.Pending;
            // A failed check holds as not yet measured: its English reason, which may name a local file, goes to the log only.
            if (answer.Value.Error != null)
                return new KeptOnOwnHold(false, part.Slot, string.Format(Strings.Parts.RetargetPartBodyNotYetFmt,
                    SlotName(inputs.GarmentSlot).ToLowerInvariant(), BodyName(bodyDir), SlotName(part.Slot).ToLowerInvariant()));
            if (answer.Value.Claims) claims.Add(part.Slot);
        }
        bool layOnBody = RetargetInputs.EffectiveReplaceSkin(replaceSkin, CrossSexEnd(ctx));
        if (StudioPartBodies.HeldPart(SourceDir, bodyDir, inputs.GarmentSlot, parts, claims, layOnBody) is not { } held)
            return KeptOnOwnHold.None;
        string own = SlotName(inputs.GarmentSlot).ToLowerInvariant(), moved = SlotName(held.Slot).ToLowerInvariant();
        string why = held.Why == StudioPartBodies.KeptOnOwnReason.NeedsNewSkin
            ? string.Format(Strings.Parts.RetargetPartBodyNeedsSkinFmt, own, BodyName(bodyDir), moved, Strings.Parts.RetargetReplaceSkin)
            : string.Format(Strings.Parts.RetargetPartBodyNotYetFmt, own, BodyName(bodyDir), moved);
        return new KeptOnOwnHold(false, held.Slot, why);
    }
}
