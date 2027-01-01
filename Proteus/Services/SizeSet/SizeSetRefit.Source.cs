using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Proteus.Localization;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;

namespace Proteus.Services;

/// <summary>
/// Which of the author's sizes each new size is cut from: the one whose body lies nearest the new size's body. Cut from
/// the author's first size instead, a bulk Rue Large came from YAB Small — the garment's cups carried 57–62 mm where
/// from YAB Large they move 19–22 — and the skin the author hid under the cups showed past their rims as holes.
/// </summary>
internal static partial class SizeSetRefit
{
    /// <summary>How far apart two candidates' 90th percentiles may be and still tie: the step below then decides.</summary>
    internal const float TieMm = 0.5f;

    /// <summary>
    /// How far a point counts at most when one size's body is measured against another's. The 20 mm the body-family
    /// reading caps at (<see cref="BodySizeMatch.NearCap"/>) would read YAB Small, Medium and Large all alike against Rue
    /// Large; their busts lie 57, 33 and 19 mm off it.
    /// </summary>
    internal const float SourceCap = 0.08f;

    /// <summary>How many of the author's sizes are read besides the first readable one; the rest are left unread.</summary>
    internal const int MostCandidates = 24;

    /// <summary>
    /// How much further, in millimetres, one of the author's sizes' skin may lie from the body it was read as made on than
    /// the best-fitting size's does, and still be a source. Luxe's "Uranus", read as Lithe Almond Large on a weak share of
    /// its skin, lies far off that body while its sisters sit on theirs; cut from it, Rue M came out a Rue L.
    /// </summary>
    internal const float MisfitMm = 12f;

    /// <summary>
    /// How far one of the author's sizes lies from a new size, in metres, by the keys <see cref="Choose{T}"/> takes in
    /// turn. Body: between the body the size was made on and the new size's, both ways (one way reads a bust that slid
    /// along the other's surface as near). Skin: the garment's own skin to the new body, all its points. Own skin: the
    /// garment's skin to the body it was read as made on (<see cref="OwnSkinFit"/>); null when unknown.
    /// </summary>
    /// <param name="ByMadeOn">Read on the body chosen under "Made on" (<see cref="Request.MadeOn"/>), not by the
    /// automatic reading: judged for misfits among those read so alone.</param>
    /// <param name="MisfitMm">How much further than the best of its kind its own skin may lie (<see cref="Misfits{T}"/>).</param>
    internal readonly record struct SourceDistance(float BodyP90, float BodyMean, float SkinP90, float SkinMean, int Order,
                                                   float? OwnSkinP90 = null, bool ByMadeOn = false,
                                                   float MisfitMm = SizeSetRefit.MisfitMm);

    /// <summary>
    /// The 90th percentile (nearest rank) of a reading; <see cref="SourceCap"/> when there is none to take — a body
    /// that could not be read, or no skin to read it by — never <see cref="BodySizeMatch.NearP90"/>'s 20 mm.
    /// </summary>
    internal static float P90(float[]? distances, float cap = SourceCap)
    {
        if (distances is not { Length: > 0 }) return cap;
        var sorted = (float[])distances.Clone();
        Array.Sort(sorted);
        int rank = (int)MathF.Ceiling(0.9f * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }

    /// <summary>The mean of a reading; <see cref="SourceCap"/> when there is none.</summary>
    internal static float Mean(float[]? distances, float cap = SourceCap)
        => distances is { Length: > 0 } ? distances.Average() : cap;

    /// <summary>
    /// How far the body at <paramref name="sourcePath"/> lies from the one at <paramref name="targetPath"/>, both ways:
    /// the larger of the two 90th percentiles, and of the two means.
    /// </summary>
    /// <param name="probesOf">A body's probe points, read once per body by the caller.</param>
    internal static (float P90, float Mean) BodyDistance(string sourcePath, string targetPath,
                                                         Func<string, Vector3[]> probesOf)
    {
        var there = BodySizeMatch.Near(probesOf(sourcePath), targetPath, out _, out _, SourceCap);
        var back = BodySizeMatch.Near(probesOf(targetPath), sourcePath, out _, out _, SourceCap);
        return (MathF.Max(P90(there), P90(back)), MathF.Max(Mean(there), Mean(back)));
    }

    /// <summary>How far a garment's own skin points lie from the body at <paramref name="targetPath"/>.</summary>
    internal static (float P90, float Mean) SkinDistance(Vector3[] skinProbes, string targetPath)
    {
        var d = skinProbes.Length == 0 ? null : BodySizeMatch.Near(skinProbes, targetPath, out _, out _, SourceCap);
        return (P90(d), Mean(d));
    }

    /// <summary>
    /// How far a garment's own skin points lie from the body it was read as made on, at the 90th percentile; null when
    /// there is nothing to tell by — no skin, or a body that could not be read — never <see cref="SourceCap"/>, so a size
    /// is not passed over for what could not be measured.
    /// </summary>
    internal static float? OwnSkinFit(Vector3[] skinProbes, string sourcePath)
        => skinProbes.Length > 0 && BodySizeMatch.Near(skinProbes, sourcePath, out _, out _, SourceCap) is { Length: > 0 } d
            ? P90(d)
            : null;

    /// <summary>
    /// A body's probe points: <see cref="BodySizeMatch.NearProbePoints"/> of its skin. Empty when unreadable — every
    /// distance to it then counts as <see cref="SourceCap"/> — said through <paramref name="note"/>.
    /// </summary>
    internal static Vector3[] BodyProbes(string path, Action<string>? note = null)
    {
        try
        {
            if (System.IO.File.Exists(path) && ModelPartReader.Read(System.IO.File.ReadAllBytes(path)) is { } body)
                return BodySizeMatch.NearProbePoints(BodySizeMatch.SkinPoints(body));
            note?.Invoke($"body {System.IO.Path.GetFileName(path)} could not be read; sizes measured against it count as "
                         + $"{SourceCap * 1000f:F0} mm off");
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException or IndexOutOfRangeException)
        {
            note?.Invoke($"body {System.IO.Path.GetFileName(path)} could not be read ({e.GetType().Name}); sizes measured "
                         + $"against it count as {SourceCap * 1000f:F0} mm off");
        }
        return [];
    }

    /// <summary>
    /// The model a piece goes onto for one of the table's sizes, when cut from a size made on <paramref name="sourceRel"/>.
    /// Its own slot's size; legs following a chest onto the legs that size's chest is worn with — the table's across
    /// body mods, the source's own family's within one. Null when there are none: Neolithe XS has no legs of its own (a
    /// garment's hem still goes onto the Small ones it is worn with, <see cref="HemRel"/>).
    /// </summary>
    internal static string? TargetRel(bool followsChest, bool across, SupportedBodies.Size size, string sourceRel)
        => !followsChest ? size.Rel
         : across ? size.LegsRel
         : SupportedBodies.FamilyLegs(sourceRel, size.Name);

    /// <summary>
    /// The legs a chest garment's hem goes onto for one of the table's sizes, when it was made on
    /// <paramref name="sourceLegsRel"/>: the legs that size's chest is worn with — the table's across body mods, the
    /// source's own family's within one. Neolithe XS has no legs of its own but is worn with the Small hips
    /// (<see cref="SupportedBodies.Size.HemLegsRel"/>): across body mods the hem goes onto those, or the source body's
    /// hips stay in the garment and the skin comes through it. Within Neolithe the hem is already on its hips: null.
    /// </summary>
    /// <param name="legsFollow">The outfit's own legs join this size and keep the author's there
    /// (<see cref="LegsFollow"/>): the hem then stays on them.</param>
    internal static string? HemRel(bool across, SupportedBodies.Size size, string sourceLegsRel, bool legsFollow)
        => !across ? SupportedBodies.FamilyLegs(sourceLegsRel, size.Name)
         : size.LegsRel ?? (legsFollow ? null : size.HemLegsRel);

    /// <summary>
    /// Whether a chest's size saved as <paramref name="option"/> is worn with legs of the outfit's own: a legs piece of
    /// its race, sized in its group, given a model by the author's option the size is cut from
    /// (<paramref name="sourceOption"/>, whose files the new option carries), by the option itself where an earlier run
    /// made it (remade, it keeps what only its old source gave), or by the mod's default files, drawn where no option
    /// gives one. Such legs keep the author's model at a size with no legs of its own, so a hem moved onto that size's
    /// hips there would sink into them. Legs only some other option gives are not worn with it. If Neolithe XS is ever
    /// given legs of its own, those legs are refitted too and this must go.
    /// </summary>
    internal static bool LegsFollow(Piece chest, string option, string? sourceOption, IReadOnlyList<Piece> pieces,
                                    IReadOnlyList<PenumbraModMeta.Redirect> redirects)
    {
        if (chest.Slot != "_top" || chest.Group is not { } group) return false;
        bool Given(string legs)
            => (sourceOption != null && ResolveOptionFile(redirects, legs, group, sourceOption) != null)
               || ResolveOptionFile(redirects, legs, group, option) != null
               || redirects.Any(r => r.Source.Length == 0 && string.Equals(r.GamePath, legs, StringComparison.OrdinalIgnoreCase));
        return pieces.Any(p => p.Slot == "_dwn" && p.FollowsChest && p.Race == chest.Race
                               && string.Equals(p.Group, group, StringComparison.OrdinalIgnoreCase) && Given(p.GamePath));
    }

    /// <summary>
    /// The nearest of <paramref name="items"/>. First, the sizes whose own skin lies more than <see cref="MisfitMm"/>
    /// further from the body they were read as than the best-fitting one's (<see cref="Misfits{T}"/>) are passed over:
    /// read as the wrong body, their body distance says nothing. Then at each key in turn — body 90th percentile, body
    /// mean, skin 90th percentile, skin mean, then the author's order — the nearest is found and only those within reach of
    /// it go on, <see cref="TieMm"/> on a percentile and nothing on a mean. A filter at each step, never a sort: "within
    /// half a millimetre" does not chain, and a comparer built on it is inconsistent.
    /// </summary>
    /// <returns>The one chosen, the key that decided it, and by how much it beat the nearest of the rest there (metres;
    /// 0 when the author's order decided). "skin fit" only when passing the misfits over changed the choice; its gap is
    /// how much better the chosen one's own skin sits than the nearest misfit's.</returns>
    internal static (T Chosen, string Step, float Gap) Choose<T>(IReadOnlyList<(T Item, SourceDistance D)> items)
    {
        var (chosen, step, gap, _) = ChooseWithMisfits(items);
        return (chosen, step, gap);
    }

    /// <summary>
    /// <see cref="Choose{T}"/>, with the misfits it passed over: what the log says of each size, so the log and the choice
    /// are one reading.
    /// </summary>
    internal static (T Chosen, string Step, float Gap, HashSet<int> Misfits) ChooseWithMisfits<T>(
        IReadOnlyList<(T Item, SourceDistance D)> items)
    {
        if (items.Count == 0) throw new ArgumentException("nothing to choose from", nameof(items));
        var all = Enumerable.Range(0, items.Count).ToList();
        var asBefore = ChooseAmong(items, all);
        var misfits = Misfits(items);
        if (misfits.Count == 0) return Result(asBefore);
        var kept = ChooseAmong(items, all.Where(i => !misfits.Contains(i)).ToList());
        if (kept.Index == asBefore.Index) return Result(asBefore);
        // One whose own fit is unknown is kept, never judged: chosen, it is said by the key that chose it.
        if (items[kept.Index].D.OwnSkinP90 == null) return Result(kept);
        float gap = misfits.Min(i => items[i].D.OwnSkinP90!.Value) - items[kept.Index].D.OwnSkinP90!.Value;
        return (items[kept.Index].Item, "skin fit", gap, misfits);

        (T, string, float, HashSet<int>) Result((int Index, string Step, float Gap) r)
            => (items[r.Index].Item, r.Step, r.Gap, misfits);
    }

    /// <summary>
    /// The indices of <paramref name="items"/> whose own skin lies more than their <see cref="SourceDistance.MisfitMm"/>
    /// further from the body they were read as than the best-fitting one's of their kind. Measured against the best, never
    /// chained; one whose fit is unknown is neither judged nor the best; none of a kind with fewer than two known.
    /// <para/>
    /// Of their kind: a size read on the body chosen under "Made on" is judged among those alone. They sit a few
    /// millimetres off a body they are an older release of, where a size read exactly sits on its own — measured against
    /// that, every one of them would be passed over.
    /// </summary>
    internal static HashSet<int> Misfits<T>(IReadOnlyList<(T Item, SourceDistance D)> items)
    {
        var misfits = new HashSet<int>();
        foreach (bool byMadeOn in new[] { false, true })
        {
            var known = Enumerable.Range(0, items.Count)
                                  .Where(i => items[i].D.ByMadeOn == byMadeOn && items[i].D.OwnSkinP90 != null).ToList();
            if (known.Count < 2) continue;
            float best = known.Min(i => items[i].D.OwnSkinP90!.Value);
            misfits.UnionWith(known.Where(i => items[i].D.OwnSkinP90!.Value > best + items[i].D.MisfitMm / 1000f));
        }
        return misfits;
    }

    /// <summary>
    /// What the log says when the size chosen is the only one of <paramref name="items"/> read on the "Made on" body: no
    /// other of its kind to judge it against, so it had no misfit check. Null otherwise.
    /// </summary>
    internal static string? LoneMadeOn<T>(IReadOnlyList<(T Item, SourceDistance D)> items, T chosen)
    {
        var madeOn = items.Where(i => i.D.ByMadeOn).ToList();
        return madeOn.Count == 1 && EqualityComparer<T>.Default.Equals(madeOn[0].Item, chosen)
            ? "the only size read on the Made on body: no misfit check"
            : null;
    }

    /// <summary>
    /// Whether an option read as the same size as an earlier one is kept beside it: when the earlier one's own skin lies
    /// more than <paramref name="misfitMm"/> (the earlier one's threshold) further from that body than the later one's —
    /// the earlier is passed over, and the later one is the size it should have been.
    /// </summary>
    internal static bool KeepsBoth(float? earlier, float? later, float misfitMm = MisfitMm)
        => earlier is { } e && later is { } l && e > l + misfitMm / 1000f;

    /// <summary>
    /// Whether an option read as the same size as a kept one sits nearer it, so it stands for that size instead (#152):
    /// both own fits known, and the later one more than <see cref="TieMm"/> nearer. Beach Briefs' "Twink (Penis)" (first)
    /// lies 2.5 mm off the TBSE size both read as; "Default (Penis)" 1.6 mm — TBSE-X is cut from Default.
    /// </summary>
    internal static bool SitsNearer(float? kept, float? later)
        => kept is { } k && later is { } l && l + TieMm / 1000f < k;

    internal enum SameSizeAction { Add, Drop, Replace }

    /// <summary>What a same-size check knows of a size read: its rig, body mod, size file, how it was read, and its fit.</summary>
    internal readonly record struct SameSizeEntry(bool Yas, string Dir, string Rel, bool ByMadeOn, bool Trusted,
                                                  float? OwnFit, float MisfitMm = MisfitMm);

    /// <summary>
    /// What to do with <paramref name="candidate"/> beside the sizes already <paramref name="kept"/>: Add it when no kept
    /// one reads as its very size and rig, or when it sits on that body where the nearest such one does not
    /// (<see cref="KeepsBoth"/>); Replace that one when it sits more than the tie nearer (<see cref="SitsNearer"/>), both
    /// read the same way and neither placed by name; else Drop it (the author's earlier one stands, as before).
    /// </summary>
    internal static (SameSizeAction Action, int Index) SameSize(IReadOnlyList<SameSizeEntry> kept, SameSizeEntry candidate,
                                                                bool nearerTwin = true)
    {
        int at = -1;
        for (int i = 0; i < kept.Count; i++)
        {
            var o = kept[i];
            if (o.Yas != candidate.Yas || !string.Equals(o.Dir, candidate.Dir, StringComparison.OrdinalIgnoreCase)
                || RefitCore.Normal(o.Rel) != RefitCore.Normal(candidate.Rel))
                continue;
            if (at < 0 || Nearer(o.OwnFit, kept[at].OwnFit)) at = i;
        }
        if (at < 0) return (SameSizeAction.Add, -1);
        var same = kept[at];
        if (KeepsBoth(same.OwnFit, candidate.OwnFit, same.MisfitMm)) return (SameSizeAction.Add, -1);
        if (nearerTwin && same.ByMadeOn == candidate.ByMadeOn && !same.Trusted && !candidate.Trusted
            && SitsNearer(same.OwnFit, candidate.OwnFit))
            return (SameSizeAction.Replace, at);
        return (SameSizeAction.Drop, at);

        // Unknown fits last; among equals the earliest (strictly nearer only).
        static bool Nearer(float? a, float? b) => a is { } x && (b is not { } y || x < y);
    }

    private static (int Index, string Step, float Gap) ChooseAmong<T>(IReadOnlyList<(T Item, SourceDistance D)> items,
                                                                     List<int> left)
    {
        var steps = new (string Name, Func<SourceDistance, float> Key, float Tie)[]
        {
            ("body", d => d.BodyP90, TieMm / 1000f),
            ("body mean", d => d.BodyMean, 0f),
            ("skin", d => d.SkinP90, TieMm / 1000f),
            ("skin mean", d => d.SkinMean, 0f),
        };
        foreach (var (name, key, tie) in steps)
        {
            float min = left.Min(i => key(items[i].D));
            var near = left.Where(i => key(items[i].D) <= min + tie).ToList();
            if (near.Count == 1)
            {
                int won = near[0];
                float gap = left.Count > 1 ? left.Where(i => i != won).Min(i => key(items[i].D)) - key(items[won].D) : 0f;
                return (won, name, gap);
            }
            left = near;
        }
        return (left.MinBy(i => items[i].D.Order), "author order", 0f);
    }

    // ── "Made on": the body the author says the mod was made on ──
    //
    // It is always used (UseOf): over whatever the automatic reading found, but for a size whose skin is plainly another
    // body's and not the chosen one's, and never given up for too little skin — a piece none of whose sizes can
    // be placed has its best one put there all the same (Sources.Force).
    //
    // Oblique, made on Bibo+ before Dawntrail, shares 1.2% of its skin points exactly with today's Bibo+ and at most 4.7%
    // with any body (YAS Tre): below the 5% a body family needs, the automatic reading places none of its sizes, and
    // rightly guesses nothing. Told the body, each size is ranked among that body's own sizes, as the Studio ranks them.

    /// <summary>
    /// How far, in metres, the best of an Ambiguous ranking on the "Made on" body may lie and still be taken: a tie
    /// between shapes of one size, not between sizes. Oblique's top Medium tied Bibo+'s Nude and Perky Medium at 2.67 and
    /// 2.70 mm, its Large Perky and Nude Large at 2.68 and 2.77, its legs' Medium Tummy Type C, B and A Medium at
    /// 0.77–0.81; its top Medium Tummy, a size apart (Nude X-Large 5.96, Large 6.04), is refused.
    /// </summary>
    internal const float MadeOnTieRms = 0.004f;

    /// <summary>
    /// How far, in metres, a size's skin may lie off the size of the "Made on" body it was read as (the 90th percentile
    /// over all its skin points, <see cref="OwnSkinFit"/>) and still be read on it: a coarse guard against a plainly wrong
    /// body, not a measure of which size. Oblique's plain sizes lie 2.7–3.1 mm off Bibo+'s, their legs 0.5; its XLarge
    /// Tummy, 12.5 mm off, is refused. It catches no body of a woman's shape: Oblique on Neolithe lies 2.7–4.2 mm off
    /// (9 of 10 tops taken), on Rosaline 5.8–9.1 (3 tops; its legs are all unclear). The author's choice is taken as said.
    /// </summary>
    internal const float MadeOnMaxOff = 0.010f;

    /// <summary>
    /// <see cref="MisfitMm"/> for a chest size read on the "Made on" body, judged among those alone: tight enough that a
    /// "Tummy" variant, read there as a larger plain size, is passed over beside the plain sizes. Oblique's plain tops lie
    /// 2.7–3.1 mm off the Bibo+ sizes they read as, its Tummy ones 5.3–6.4 mm (Medium Tummy unclear, XLarge Tummy 12.5 mm
    /// off): 1.5 mm over the best keeps every plain size by 1.1 mm and passes every Tummy one over by 1.1 mm. At 12 mm,
    /// Bibo M, Rue M and L, YAB M and L were all cut from a Tummy size.
    /// </summary>
    internal const float MadeOnMisfitTopMm = 1.5f;

    /// <summary>
    /// <see cref="MadeOnMisfitTopMm"/> for legs. Oblique's Tummy legs read as the very Type C sizes its plain ones do
    /// (0.6 mm off against 0.5) and are dropped as the same size, so no threshold tells them apart, and none needs to; the
    /// chest's serves.
    /// </summary>
    internal const float MadeOnMisfitLegsMm = MadeOnMisfitTopMm;

    /// <summary>The misfit threshold of a size read on the "Made on" body, by its piece's slot.</summary>
    internal static float MadeOnMisfitMm(string slot) => slot == "_dwn" ? MadeOnMisfitLegsMm : MadeOnMisfitTopMm;

    /// <summary>What reading a size on the "Made on" body came to.</summary>
    internal enum MadeOnFit
    {
        /// <summary>Read as one of its sizes.</summary>
        Taken,
        /// <summary>The body has no size of the piece's slot and race.</summary>
        NoSizes,
        /// <summary>Too little of the garment's skin to tell by.</summary>
        NoEvidence,
        /// <summary>Its sizes could not be told apart: an Ambiguous ranking past <see cref="MadeOnTieRms"/>, or one read
        /// off the cloth.</summary>
        Unclear,
        /// <summary>Its skin lies further than <see cref="MadeOnMaxOff"/> off the size it was read as.</summary>
        TooFar,
        /// <summary>Not enough skin to tell by, and placed on the body's size its option name gives (KAN-6).</summary>
        Trusted,
        /// <summary>Not enough skin to tell by, and its option name gives none of the body's sizes.</summary>
        NoMatch,
        /// <summary>Not enough skin to tell by, and Proteus knows no named sizes of the body for the piece.</summary>
        NoTable,
    }

    /// <summary>
    /// A size placed on the "Made on" body by its option name, its garment having too little skin to read
    /// (<see cref="TrustOn"/>).
    /// </summary>
    /// <param name="Key">The table's body (<see cref="SupportedBodies.Body.Key"/>).</param>
    /// <param name="Size">The table's size name ("S", "WC").</param>
    /// <param name="On">The body's option it was placed on: the size's own model, or, for legs following a chest, the
    /// legs that chest size is worn with.</param>
    /// <param name="Legs">For a chest, the legs its hem sits on; null to leave the hips as they are.</param>
    /// <param name="Given">Placed by the size chosen with "Made on" or the CLI's --made-on-size (<see cref="TrustOnOrGiven"/>), not by the
    /// option's own name.</param>
    internal sealed record TrustedSize(string Key, string Size, BodyOption On, BodyOption? Legs, bool Given = false);

    /// <summary>
    /// Whether a size whose reading on the "Made on" body came to <paramref name="fit"/> is placed there by its name: only
    /// when the garment itself has nothing to say — no skin (<see cref="Confidence.NoBodyMesh"/>), or too little even for
    /// the cloth (<see cref="Confidence.TooLittle"/>). Skin that disagrees with the body is not overruled here, nor a body
    /// whose files could not be read; only when nothing of the piece could be placed does a name, or the size chosen, go
    /// before such skin (<see cref="ForcedOn"/>).
    /// </summary>
    internal static bool Trusts(Confidence confidence, MadeOnFit fit)
        => fit == MadeOnFit.NoEvidence && confidence is Confidence.NoBodyMesh or Confidence.TooLittle;

    /// <summary>
    /// The "Made on" body's size an option name gives (KAN-6): the table size named so exactly ("WC", "Rue WC"), else the
    /// one size word it carries (<see cref="SupportedBodies.SizeToken"/>); never one naming another body. Legs following a
    /// chest are named by the chest group, so <paramref name="table"/> is then the chest table, and they go onto the legs
    /// that chest size is worn with. Never guessed by the author's order.
    /// </summary>
    /// <param name="slot">The piece's slot.</param>
    /// <param name="madeOn">The "Made on" body's catalog.</param>
    internal static (TrustedSize? Trusted, MadeOnFit Fit, string Why) TrustOn(string? option, SupportedBodies.Body? table,
                                                                                BodySizeCatalog madeOn, string slot,
                                                                                string race, bool followsChest)
    {
        if (table == null || table.Sizes.All(s => s.Name.Length == 0))
            return (null, MadeOnFit.NoTable, "no named sizes of the body for this piece");
        if (option == null) return (null, MadeOnFit.NoMatch, "no option name");
        if (SupportedBodies.NamesOtherBody(option, table.Key) is { } other)
            return (null, MadeOnFit.NoMatch, $"names another body ({other})");
        if (SupportedBodies.SizeNamed(option, table) is not { } size)
            return (null, MadeOnFit.NoMatch, $"its name gives no size of {table.Label}");

        string label = SupportedBodies.OptionName(table, size);
        if (followsChest)
        {
            if (size.LegsRel == null) return (null, MadeOnFit.NoMatch, $"{label} has no legs of its own");
            return OptionByFile(madeOn.For("_dwn", race), size.LegsRel) is { } legsOn
                ? (new TrustedSize(table.Key, size.Name, legsOn, null), MadeOnFit.Trusted, $"the legs of {label}")
                : (null, MadeOnFit.NoMatch, $"the body lacks {size.LegsRel}");
        }
        if (OptionByFile(madeOn.For(slot, race), size.Rel) is not { } on)
            return (null, MadeOnFit.NoMatch, $"the body lacks {size.Rel}");
        BodyOption? legs = size.LegsRel != null ? OptionByFile(madeOn.For("_dwn", race), size.LegsRel) : null;
        string why = slot == "_top" && legs == null ? $"{label}, hips left as they are" : label;
        return (new TrustedSize(table.Key, size.Name, on, legs), MadeOnFit.Trusted, why);
    }

    /// <summary>
    /// Whether an option name gives a size, of <paramref name="table"/> or of anything (<see cref="SupportedBodies.AnySizeWord"/>):
    /// a piece any of whose options does is never placed by the size given.
    /// </summary>
    internal static bool GivesSize(string? name, SupportedBodies.Body table)
        => SupportedBodies.SizeNamed(name, table) != null || SupportedBodies.AnySizeWord(name);

    /// <summary>
    /// <see cref="TrustOn"/>, and, when it places nothing, the size given (<see cref="Request.MadeOnSize"/>) — only for a piece no
    /// option name of which gives a size (<see cref="GivesSize"/>), on an option naming no other body, and only a size of
    /// this piece's table: a chest or legs piece, a skinless shoe placed on the legs (<see cref="EndByName"/>), or a
    /// glove-slot jacket placed on the chest (<see cref="PlaceJacketOnMadeOn"/>).
    /// <paramref name="slot"/> is the body slot placed on — never a shoe's or glove's own, which this refuses. Without a
    /// given size it is <see cref="TrustOn"/> exactly.
    /// </summary>
    /// <param name="pieceOptions">Every option name of the piece, this one among them.</param>
    /// <param name="madeOnSize">The size given; null for none.</param>
    internal static (TrustedSize? Trusted, MadeOnFit Fit, string Why) TrustOnOrGiven(string? option,
                                                                                       IReadOnlyList<string?> pieceOptions,
                                                                                       string? madeOnSize,
                                                                                       SupportedBodies.Body? table,
                                                                                       BodySizeCatalog madeOn, string slot,
                                                                                       string race, bool followsChest)
    {
        var byName = TrustOn(option, table, madeOn, slot, race, followsChest);
        if (byName.Trusted != null || madeOnSize == null || IsEnd(slot) || table == null || byName.Fit == MadeOnFit.NoTable)
            return byName;
        if (SupportedBodies.NamesOtherBody(option, table.Key) != null) return byName;
        string nor = $"{byName.Why}; nor does --made-on-size {madeOnSize}";
        if (pieceOptions.Any(o => GivesSize(o, table)))
            return (null, byName.Fit, $"{nor}: an option name of the piece gives a size");
        if (SupportedBodies.SizeNamed(madeOnSize, table) == null)
            return (null, MadeOnFit.NoMatch, $"{nor}: {table.Label} has no such size for this piece");
        var given = TrustOn(madeOnSize, table, madeOn, slot, race, followsChest);
        return given.Trusted is { } t
            ? (t with { Given = true }, given.Fit, given.Why)
            : (null, given.Fit, $"{nor}: {given.Why}");
    }

    /// <summary>What "Check in game" says of a size cut from a placed one: by the option's name, or by --made-on-size.</summary>
    internal static string TrustedWarning(string piece, string madeOnName, TrustedSize trusted)
        => trusted.Given ? string.Format(Strings.SizeSet.MadeOnGivenFmt, piece, madeOnName, trusted.Size)
                         : string.Format(Strings.SizeSet.MadeOnTrustedFmt, piece, madeOnName);

    /// <summary>
    /// The author's option placed by name (<see cref="TrustOn"/>) on the very size a target is — the same table body and
    /// the same model — or null: that size is the author's own, never remade. By model, not by body folder, so a second
    /// installed copy of the body is still that size, and a YAS size is never a plain one.
    /// </summary>
    internal static string? TrustedOwn(IEnumerable<(string? Option, TrustedSize? Trusted)> choices, string key, string rel)
    {
        string want = RefitCore.Normal(rel);
        foreach (var (option, trusted) in choices)
            if (option != null && trusted != null && trusted.Key == key && RefitCore.Normal(trusted.On.Rel) == want)
                return option;
        return null;
    }

    /// <summary>
    /// Whether a ranking of one of the author's sizes among the "Made on" body's sizes is taken, and if not, why.
    /// </summary>
    /// <param name="sizes">How many sizes of the piece's slot and race the body has.</param>
    /// <param name="ownFit">The size's skin against the body's best size (<see cref="OwnSkinFit"/>); null when unknown.</param>
    internal static MadeOnFit JudgeMadeOn(int sizes, BodySizeMatch.Ranking ranking, float? ownFit)
    {
        if (sizes == 0) return MadeOnFit.NoSizes;
        if (ranking.Best is not { } best || ranking.Confidence is Confidence.NoBodyMesh or Confidence.TooLittle)
            return MadeOnFit.NoEvidence;
        if (ranking.Confidence == Confidence.Ambiguous && (ranking.FromCloth || best.Rms > MadeOnTieRms))
            return MadeOnFit.Unclear;
        if (ownFit > MadeOnMaxOff) return MadeOnFit.TooFar;
        return MadeOnFit.Taken;
    }

    /// <summary>
    /// What one of the author's files was read as: automatically, or on the "Made on" body (<see cref="ReadByMadeOn"/>),
    /// with that reading's verdict. What hangs on the file alone is kept for the run (<see cref="SkinReading"/>), so a file
    /// read twice is answered alike.
    /// </summary>
    /// <param name="Pick">The size it was read as; null when the reading was not taken.</param>
    /// <param name="Fit">The verdict; null when the "Made on" body is not installed.</param>
    /// <param name="Trusted">Placed by its name, its garment having too little skin to read (KAN-6); else null.</param>
    internal sealed record SourceReading(AutoRefitDecisions.Pick? Pick, bool ReadByMadeOn, MadeOnFit? Fit,
                                         TrustedSize? Trusted = null)
    {
        /// <summary>The size of the "Made on" body it lies nearest, taken or not; null when nothing on it says.</summary>
        public BodySizeMatch.Score? Nearest { get; init; }

        /// <summary><see cref="Nearest"/> was read off the cloth, whose score is no skin's.</summary>
        public bool NearestByCloth { get; init; }

        /// <summary>How far its skin lies off <see cref="Nearest"/> (<see cref="OwnSkinFit"/>).</summary>
        public float? NearestOff { get; init; }

        /// <summary>It has too little skin to read, as the ranking put it: only its option's name can place it.</summary>
        public string? Bare { get; init; }

        /// <summary>How many of its skin points only the body the automatic reading found explains
        /// (<see cref="BodySizeMatch.ExactOnlyOn"/>); 0 when that reading was not a usable one on another body.</summary>
        public int OwnPoints { get; init; }

        /// <summary><see cref="OwnPoints"/> as a share of all its skin points.</summary>
        public float OwnShare { get; init; }
    }

    /// <summary>
    /// How much of a size's skin must be another body's alone, point for point, for it to be that body's own size and not
    /// the one chosen's (<see cref="UseOf"/>). An author's own size is rarely Exact, the garment hiding or reshaping some of
    /// the skin: of Equinox's own YAB and Rue sizes, 54 to 88% is that body's and not Bibo+'s. Oblique and Equinox's old
    /// Bibo+ sizes share at most 5% with any other body, by chance. The line is the one below which an exact share places
    /// no garment (<see cref="AutoRefitDecisions.WeakShare"/>).
    /// </summary>
    internal const float AnotherBodys = AutoRefitDecisions.WeakShare;

    /// <summary>Which answer a size's source is taken from (<see cref="UseOf"/>).</summary>
    internal enum SourceUse
    {
        /// <summary>The automatic reading's.</summary>
        Automatic,
        /// <summary>The body chosen under "Made on", read or placed by name there.</summary>
        Pick,
        /// <summary>The body chosen, which could not say which of its sizes: put there by best guess when the piece has no
        /// other, else left out.</summary>
        SetAside,
        /// <summary>Neither.</summary>
        Nothing,
    }

    /// <summary>
    /// Whether a size is taken as the automatic reading found it or as the body chosen under "Made on" says: the one rule
    /// every reader of a chest or legs source asks. The body chosen wins, except over
    /// <list type="bullet">
    /// <item>a reading on that very body;</item>
    /// <item>one on another body whose skin it plainly is: at least <see cref="BodySizeMatch.MinEvidence"/> points the
    /// chosen body does not explain, and read Exact or they are <see cref="AnotherBodys"/> of its skin. A mod carrying
    /// sizes for several bodies, whose own YAB size is no Bibo one;</item>
    /// <item>any usable one when the chosen body has no model of the part, or is not installed: it can say nothing.</item>
    /// </list>
    /// </summary>
    /// <param name="onPick">The size on the body chosen; asked for only when it matters.</param>
    internal static SourceUse UseOf(AutoRefitDecisions.Pick? auto, string? madeOn, Func<SourceReading> onPick)
    {
        bool usable = auto != null && AutoRefitDecisions.Proceed(auto.Confidence);
        if (madeOn == null) return usable ? SourceUse.Automatic : SourceUse.Nothing;
        if (usable && string.Equals(auto!.Dir, madeOn, StringComparison.OrdinalIgnoreCase)) return SourceUse.Automatic;
        var read = onPick();
        if (read.Fit is null or MadeOnFit.NoSizes) return usable ? SourceUse.Automatic : SourceUse.Nothing;
        if (usable && read.OwnPoints >= BodySizeMatch.MinEvidence
            && (auto!.Confidence == Confidence.Exact || read.OwnShare >= AnotherBodys)) return SourceUse.Automatic;
        return read.Pick != null ? SourceUse.Pick : SourceUse.SetAside;
    }

    /// <summary>
    /// Whether a chest or legs size read automatically is said under "Check in game" once a size is cut from it: with
    /// "Made on" set, kept on another body mod than the one chosen (<see cref="UseOf"/>), Exact or not — the author said
    /// otherwise. Never for shoes and gloves, always read automatically.
    /// </summary>
    internal static bool WarnsOtherBody(string? madeOn, string slot, SourceReading reading)
        => madeOn != null && !IsEnd(slot) && !reading.ReadByMadeOn && reading.Pick is { } pick
           && !string.Equals(pick.Dir, madeOn, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The note for a chest or legs piece none of whose sizes could be read: without "Made on", that the body could not be
    /// told and may be chosen; with it, why it could not be read on that body.
    /// </summary>
    /// <param name="madeOnName">What the "Made on" body is called; its folder when not installed.</param>
    /// <param name="missing">The "Made on" body is not installed.</param>
    /// <param name="fits">The verdicts of the sizes read on it.</param>
    /// <param name="noneParsed">Every one of the piece's own files is missing, empty or no model
    /// (<see cref="PieceFilesUnparsable"/>): choosing "Made on" can't make it readable — and would turn off the #43
    /// fallback that makes the women's piece men's — so it is not advised (#46).</param>
    internal static (string Note, string Code) UnreadableNote(string piece, string? madeOn, string? madeOnName, bool missing,
                                                              IReadOnlyCollection<MadeOnFit> fits, bool noneParsed)
    {
        var s = Strings.SizeSet;
        if (madeOn == null)
            return (string.Format(noneParsed ? s.UnreadableFmt : s.UnreadableMadeOnFmt, piece), Codes.Unreadable);
        string name = madeOnName ?? madeOn;
        if (missing) return (string.Format(s.MadeOnMissingFmt, piece, name), Codes.NotMadeOn);
        // None read on it at all: its files could not be read, which is no reason to doubt the body chosen.
        if (fits.Count == 0) return (string.Format(s.UnreadableFmt, piece), Codes.Unreadable);
        // Too little skin to read anywhere, and nothing to place it by: the body has no named sizes, or the names none.
        if (fits.All(f => f == MadeOnFit.NoTable))
            return (string.Format(s.MadeOnNoSizeTableFmt, piece, name), Codes.NotMadeOn);
        if (fits.All(f => f is MadeOnFit.NoMatch or MadeOnFit.NoTable))
            return (string.Format(s.MadeOnNoSizeNameFmt, piece, name), Codes.NotMadeOn);
        if (fits.All(f => f == MadeOnFit.NoSizes))
            return (string.Format(s.MadeOnNoModelsFmt, piece, name), Codes.NotMadeOn);
        if (fits.All(f => f == MadeOnFit.Unclear))
            return (string.Format(s.MadeOnUnclearFmt, piece, name), Codes.NotMadeOn);
        return (string.Format(s.NotMadeOnFmt, piece, name), Codes.NotMadeOn);
    }

    /// <summary>
    /// Whether every one of a piece's own files (<see cref="Piece.Options"/>, which <see cref="PiecesOf"/> already
    /// limits to the author's) is missing, zero bytes or rejected by the model parser — the rule the #43 fallback uses
    /// (<see cref="Unparsable"/>): a file that can't be opened is not counted, and a piece with no files is false.
    /// </summary>
    internal static bool PieceFilesUnparsable(string modRoot, Piece piece)
        => piece.Options.Count > 0 && piece.Options.All(o => Unparsable(modRoot, o.File));

    /// <summary>
    /// One of the author's files as the "Made on" body alone answers it, read once a run: all that hangs on the file, and
    /// nothing of its option — a file too bare to read (<see cref="SourceReading.Bare"/>) is placed by name per piece.
    /// </summary>
    /// <param name="auto">The automatic reading of the same file, by the same <paramref name="preferred"/>.</param>
    /// <param name="open">The file's model and bones; asked for only when it was not read before. Null can't be read.</param>
    internal static SourceReading? SkinReading(Request request, BodyModIndex.Entry body, string file, string slot, string race,
                                              string preferred, AutoRefitDecisions.Pick? auto,
                                              Dictionary<string, SourceReading> madeOnReadings,
                                              Func<(ModelParts Garment, IReadOnlySet<string> Bones)?> open, string name,
                                              Action<string> note)
    {
        string key = ReadingKey(file, slot, race, preferred, body.Dir);
        if (madeOnReadings.TryGetValue(key, out var known))
        {
            note($"{file} was read on the Made on body before in this run");
            return known;
        }
        if (open() is not { } model) return null;
        var read = ReadOn(model.Garment, model.Bones, slot, race, body, name, note);
        if (auto != null && AutoRefitDecisions.Proceed(auto.Confidence) && !string.Equals(auto.Dir, body.Dir, StringComparison.OrdinalIgnoreCase)
            && request.Bodies.FirstOrDefault(b => string.Equals(b.Dir, auto.Dir, StringComparison.OrdinalIgnoreCase)) is { } other)
        {
            int own = BodySizeMatch.ExactOnlyOn(model.Garment, other.Catalog.PathOf(auto.Option),
                                                read.Nearest is { } on ? body.Catalog.PathOf(on.Option) : null);
            read = read with { OwnPoints = own, OwnShare = own / (float)Math.Max(1, BodySizeMatch.AllSkinPoints(model.Garment).Count) };
            note($"{name}: {own} ({read.OwnShare:P1}) of its skin points lie exactly on {other.Name} and not on {body.Name}");
        }
        return madeOnReadings[key] = read;
    }

    /// <summary>
    /// What a chest or legs piece counts as made on for the shoe, glove or wrists piece beside it: what its own sizes are
    /// cut from. The body chosen under "Made on" when its skin reads there over a usable automatic reading, at Guess — else
    /// the automatic reading, as ever (one placed by name, or by guess, says nothing of the limb).
    /// </summary>
    /// <param name="madeOnReadings">The run's readings on the "Made on" body; null leaves the automatic one.</param>
    private static AutoRefitDecisions.Pick? BesideAs(Request request, string file, string slot, string race, string preferred,
                                                     AutoRefitDecisions.Pick? auto,
                                                     Dictionary<string, SourceReading>? madeOnReadings,
                                                     Func<(ModelParts Garment, IReadOnlySet<string> Bones)?> open,
                                                     Action<string> note)
    {
        if (madeOnReadings == null || auto == null || !AutoRefitDecisions.Proceed(auto.Confidence)
            || request.MadeOn is not { } dir
            || request.Bodies.FirstOrDefault(b => string.Equals(b.Dir, dir, StringComparison.OrdinalIgnoreCase)) is not { } body)
            return auto;
        SourceReading? read = null;
        var use = UseOf(auto, dir, () => read = SkinReading(request, body, file, slot, race, preferred, auto, madeOnReadings,
                                                            open, file, note) ?? new SourceReading(null, true, null));
        return use == SourceUse.Pick ? read!.Pick! with { Confidence = Confidence.Guess } : auto;
    }

    /// <summary>
    /// One of the author's sizes ranked among the "Made on" body's sizes of its slot and race, and judged
    /// (<see cref="JudgeMadeOn"/>). Every reading is logged, with the runner-up of a taken Ambiguous one.
    /// </summary>
    private static SourceReading ReadOn(ModelParts garment, IReadOnlySet<string> bones, string slot, string race,
                                        BodyModIndex.Entry body, string name, Action<string> note)
    {
        var options = body.Catalog.For(slot, race);
        if (options.Count == 0)
        {
            note($"{name}: {body.Name} has no {slot} model for c{race}");
            return new SourceReading(null, true, MadeOnFit.NoSizes);
        }
        var ranking = BodySizeMatch.Rank(garment, options, body.Catalog.PathOf, bones);
        float? own = ranking.Best is { } top
            ? OwnSkinFit(BodySizeMatch.NearProbePoints(BodySizeMatch.SkinPoints(garment)), body.Catalog.PathOf(top.Option)) : null;
        var fit = JudgeMadeOn(options.Count, ranking, own);
        var read = new SourceReading(null, true, fit)
        {
            // A score at the reach is one of nothing near it.
            Nearest = ranking.Best is { } n && n.Rms < BodySizeMatch.Reach ? n : null,
            NearestByCloth = ranking.FromCloth,
            NearestOff = own,
        };
        // Nothing on the garment to read it by: the author's name for the size says which of the body's it is (KAN-6).
        if (Trusts(ranking.Confidence, fit)) return read with { Bare = ranking.Confidence.ToString() };
        string said = ranking.Best is { } b
            ? $"{b.Option.Label} ({ranking.Confidence}{(ranking.FromCloth ? ", from the cloth" : "")}, rms {b.Rms * 1000f:F2} mm"
              + (own is { } o ? $", own body {o * 1000f:F1} mm" : "") + ")"
            : $"nothing ({ranking.Confidence})";
        if (fit == MadeOnFit.Taken && ranking.Confidence == Confidence.Ambiguous && ranking.Scores.Count > 1)
            said += $", runner-up {ranking.Scores[1].Option.Label} {ranking.Scores[1].Rms * 1000f:F2} mm";
        note($"{name} read on {body.Name}: {said}" + (fit == MadeOnFit.Taken ? "" : $"; not taken ({fit})"));
        return fit == MadeOnFit.Taken
            ? read with { Pick = new AutoRefitDecisions.Pick(body.Dir, ranking.Best!.Value.Option, ranking.Confidence, ranking.FromCloth) }
            : read;
    }

    /// <summary>
    /// A size too bare of skin to read, placed on the "Made on" body by its option name (<see cref="TrustOn"/>), and the
    /// placing logged.
    /// </summary>
    /// <param name="read">What the reading on the body came to, for the log.</param>
    /// <param name="pieceOptions">Every option name of the piece (see <see cref="TrustOnOrGiven"/>).</param>
    /// <param name="madeOnSize">The size --made-on-size gave; null for none.</param>
    private static SourceReading PlaceByName(BodyModIndex.Entry body, string slot, string race, string name,
                                             Action<string> note, string? option, bool yas, bool followsChest, string read,
                                             IReadOnlyList<string?> pieceOptions, string? madeOnSize)
    {
        var table = SupportedBodies.MadeOnTable(body, followsChest ? "_top" : slot, race, yas);
        var (trusted, placed, why) = TrustOnOrGiven(option, pieceOptions, madeOnSize, table, body.Catalog, slot, race,
                                                    followsChest);
        if (trusted is { } t)
        {
            note(t.Given
                ? $"{name} hasn't enough skin to tell its size by ({read}): taken as {body.Name} {t.On.Label} by --made-on-size {madeOnSize} ({why})"
                : $"{name} hasn't enough skin to tell its size by ({read}): taken as {body.Name} {t.On.Label} by its name ({why})");
            return new SourceReading(new AutoRefitDecisions.Pick(body.Dir, t.On, Confidence.NoBodyMesh, false), true,
                                     MadeOnFit.Trusted, t);
        }
        note($"{name} hasn't enough skin to tell its size by ({read}), and is not placed on {body.Name} by its name: {why}");
        return new SourceReading(null, true, placed);
    }

    /// <summary>
    /// The named sizes of the "Made on" body that can place a piece of a mod needing <paramref name="needs"/>: those of the
    /// tables its pieces take their sizes from, in the tables' order. Empty for a body with none for them, by name.
    /// </summary>
    internal static IReadOnlyList<string> MadeOnSizes(BodyModIndex.Entry madeOn, OfferBasis needs)
        => needs.Needs.Concat((needs.Shared ?? []).Select(p => (Race: "0201", p.Slot))).Distinct()
                .SelectMany(n => new[] { false, true }.Select(yas => SupportedBodies.MadeOnTable(madeOn, n.Slot, n.Race, yas)))
                .OfType<SupportedBodies.Body>().SelectMany(t => t.Sizes).Select(s => s.Name).Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Whether a reading on the "Made on" body was a placing by name, which hangs on the option and on whether
    /// the piece follows a chest — not on the file alone, as the run's readings are kept.</summary>
    internal static bool ByName(SourceReading reading) => reading.Fit is MadeOnFit.Trusted or MadeOnFit.NoMatch or MadeOnFit.NoTable;

    /// <summary>The key followers find their lead's choice by: an option is one size per race of its group.</summary>
    internal static string LeadKey(string group, string race, string option) => group + "|" + race + "|" + option;

    /// <summary>
    /// The file an option of <paramref name="group"/> gives <paramref name="gamePath"/>, from the mod's manifest — not
    /// from <see cref="Piece.Options"/>, which lists a file shared by several sizes once, under the first. Null when
    /// that option gives the path nothing.
    /// </summary>
    internal static string? ResolveOptionFile(IReadOnlyList<PenumbraModMeta.Redirect> redirects, string gamePath,
                                              string group, string option)
    {
        string source = group + " / " + option;
        return redirects.FirstOrDefault(r => string.Equals(r.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                             && string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase)).File;
    }

    /// <summary>The author's file a size of <paramref name="piece"/> cut from <paramref name="option"/> was made of, for
    /// its record: by the manifest, else as the piece lists it; null when neither names it.</summary>
    private static string? SourceFileOf(Piece piece, IReadOnlyList<PenumbraModMeta.Redirect> redirects, string group, string? option)
        => (option == null ? null : ResolveOptionFile(redirects, piece.GamePath, group, option))
           ?? piece.Options.FirstOrDefault(o => string.Equals(o.Option, option, StringComparison.OrdinalIgnoreCase)).File;

    /// <summary>Why a candidate is no source for a size: its target is the very size it was made on.</summary>
    internal const string MadeOnIt = "the size it was made on";

    /// <summary>
    /// Why one of the author's sizes may not be refitted onto <paramref name="to"/>, or null when it may: no size to go
    /// onto; made on that very size; or made on another family of the target's own body mod (Neolithe's neobelly is not
    /// its almond, and a refit between them within the mod skips what a refit between bodies does).
    /// </summary>
    internal static string? Ineligible(string sourceDir, BodyOption source, bool family, string targetDir, BodyOption? to)
    {
        if (to == null) return "no size of its own to go onto";
        if (AutoRefitDecisions.SameFile(sourceDir, source, targetDir, to)) return MadeOnIt;
        if (!string.Equals(sourceDir, targetDir, StringComparison.OrdinalIgnoreCase)) return null;
        if (family && SupportedBodies.Template(source.Rel)?.Pattern != SupportedBodies.Template(to.Rel)?.Pattern)
            return "another family of its body";
        return null;
    }

    /// <summary>
    /// Of the sizes that may go onto a target, the ones rigged as the target body is — YAS or not — when there are any:
    /// a mod listing Neolithe's sizes (no YAS) before its YAB ones (YAS) still cuts Rue's YAS Large from YAB Large. None
    /// rigged alike, all of them, as the only source always was.
    /// </summary>
    internal static List<T> RiggedAlike<T>(IReadOnlyList<T> eligible, Func<T, bool> yas, bool targetYas)
    {
        var alike = eligible.Where(c => yas(c) == targetYas).ToList();
        return alike.Count > 0 ? alike : eligible.ToList();
    }

    /// <summary>One of the author's sizes of a piece, read: what a new size may be cut from.</summary>
    private sealed class Candidate(string? option, string file, byte[] bytes, ModelParts garment, HashSet<string> bones,
                                   int order)
    {
        public string? Option { get; } = option;
        public string File { get; } = file;
        public byte[] Bytes { get; } = bytes;
        public ModelParts Garment { get; } = garment;
        public HashSet<string> Bones { get; } = bones;
        public int Order { get; } = order;
        public bool Yas { get; } = SupportedBodies.IsYas(bones);

        /// <summary>What it was made on; null until read, or when it could not be.</summary>
        public AutoRefitDecisions.Pick? Pick { get; set; }
        public BodyModIndex.Entry Entry { get; set; } = null!;
        public string SourcePath { get; set; } = "";

        /// <summary>Read or placed on the body chosen under "Made on", not automatically.</summary>
        public bool ReadByMadeOn { get; set; }

        /// <summary>How much further than the best of its kind its own skin may lie (<see cref="Misfits{T}"/>).</summary>
        public float MisfitMm { get; set; } = SizeSetRefit.MisfitMm;

        /// <summary>Kept on another body than the one chosen under "Made on" (<see cref="WarnsOtherBody"/>): a size cut from
        /// it is said under "Check in game".</summary>
        public bool OtherBody { get; set; }

        /// <summary>How it was put on the "Made on" body, the piece having no size that could be placed there
        /// (<see cref="ForcedOn"/>); null when it was read or placed. Never the author's own size of it, and said under
        /// "Check in game".</summary>
        public ForcedBy? Forced { get; set; }

        /// <summary>Placed on the "Made on" body by its option name, too bare of skin to read (KAN-6); else null.</summary>
        public TrustedSize? Trusted { get; set; }

        /// <summary>Its distances, with its kind and threshold.</summary>
        public SourceDistance Distance(float bodyP90, float bodyMean, float skinP90, float skinMean)
            => new(bodyP90, bodyMean, skinP90, skinMean, Order, OwnFit, ReadByMadeOn, MisfitMm);

        private Vector3[]? skinProbes;
        public Vector3[] SkinProbes => skinProbes ??= BodySizeMatch.NearProbePoints(BodySizeMatch.SkinPoints(Garment));

        private bool ownFitRead;
        private float? ownFit;
        /// <summary>How far its skin lies from the body it was read as made on (<see cref="OwnSkinFit"/>), read once.</summary>
        public float? OwnFit
        {
            get
            {
                if (!ownFitRead) (ownFit, ownFitRead) = (OwnSkinFit(SkinProbes, SourcePath), true);
                return ownFit;
            }
        }

        private List<IReadOnlyCollection<int>>? shape;
        private List<string> shapeNames = [];
        public List<IReadOnlyCollection<int>> Shape => shape ??= RefitCore.ShapePieces(Garment, RefitCore.DefaultKeepShape(Garment),
                                                                                       out shapeNames);
        public List<string> ShapeNames { get { _ = Shape; return shapeNames; } }

        // Read once, the first time a size cut from it asks (see RunPiece).
        public bool LegsRead, BeneathRead, HandsRead;
        /// <summary>Its cloth reaches the hand (<see cref="RefitCore.ClothReachesHands"/>), once <see cref="HandsRead"/>.</summary>
        public bool Reaches;
        public BodyOption? SourceLegs;
        public RefitCore.ChestBeneath? Beneath;

        public string Name => Option ?? File;
    }

    /// <summary>
    /// The author's sizes of one piece, read and placed: the first one whose body reads — the primary, which picks the
    /// bodies' YAS or plain sizes and the family's size list, as the only source did — and up to
    /// <see cref="MostCandidates"/> more. Another option is read when a follower asks for it by file.
    /// </summary>
    private sealed class Sources
    {
        private readonly string root, slot, race, preferred;
        private readonly bool followsChest;
        private readonly Request request;
        private readonly IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods;
        private readonly Dictionary<string, AutoRefitDecisions.Pick?> readings;
        private readonly Dictionary<string, SourceReading> madeOnReadings;
        private readonly BodyModIndex.Entry? madeOn;
        private readonly Action<string> note;
        private readonly Dictionary<string, Candidate?> byFile = new(StringComparer.Ordinal);
        // The files the body chosen under "Made on" could not place a size of, and whether nothing of the piece was placed:
        // then the best of them is, and any other a follower's lead asks for.
        private readonly Dictionary<string, (Candidate Of, SourceReading Read)> setAside = new(StringComparer.Ordinal);
        private bool nothingPlaced;
        // Every option name of the piece: none giving a size lets --made-on-size place it (TrustOnOrGiven).
        private readonly IReadOnlyList<string?> pieceOptions;
        // The names of every author's option giving a file (NamesGiving); asked only for one that is forced.
        private readonly Func<string, IReadOnlyList<string>> namesGiving;

        /// <summary>The ones a size chooses among, in the author's order.</summary>
        public List<Candidate> Choices { get; } = [];
        public Candidate? Primary { get; private set; }

        private static SameSizeEntry Entry(Candidate c)
            => new(c.Yas, c.Pick!.Dir, c.Pick.Option.Rel, c.ReadByMadeOn, c.Trusted != null, c.OwnFit, c.MisfitMm);

        /// <summary>The verdicts of the sizes read on the "Made on" body: what a piece with none read is told.</summary>
        public List<MadeOnFit> Fits { get; } = [];

        /// <summary>What each file of this piece counts as, for <see cref="OtherVariants"/>: the automatic reading where it
        /// is taken, null where the "Made on" body's is instead, and then that one.</summary>
        public Dictionary<string, AutoRefitDecisions.Pick?> AsRead { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, SourceReading> AsReadOnMadeOn { get; } = new(StringComparer.Ordinal);

        /// <summary>A size needed "Made on", and the body chosen there is not installed.</summary>
        public bool MadeOnMissing { get; private set; }

        /// <summary>What the body chosen under "Made on" is called, or null.</summary>
        public string? MadeOnName => madeOn?.Name;

        /// <summary>The body chosen under "Made on"; null when none is, or it is not installed.</summary>
        public BodyModIndex.Entry? MadeOnEntry => madeOn;

        /// <param name="madeOnReadings">What sizes were read as on the "Made on" body this run (see
        /// <see cref="SourceReading"/>), beside the automatic <paramref name="readings"/>.</param>
        /// <param name="namesGiving">The option names a file goes by, where the piece's own group is not all there is to
        /// ask (a women's model standing for a men's); null asks that.</param>
        public Sources(Request request, Piece piece, string preferred,
                       IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods,
                       Dictionary<string, AutoRefitDecisions.Pick?> readings,
                       Dictionary<string, SourceReading> madeOnReadings, Action<string> note, CancellationToken ct,
                       Func<string, IReadOnlyList<string>>? namesGiving = null)
        {
            this.request = request;
            this.namesGiving = namesGiving ?? (file => NamesGiving(PenumbraModMeta.ReadAllRedirects(request.ModRoot), piece,
                                                                   OurNames(request.ModRoot, piece.Group), file));
            root = request.ModRoot;
            slot = piece.Slot;
            race = piece.Race;
            followsChest = piece.FollowsChest;
            this.preferred = preferred;
            this.mods = mods;
            this.readings = readings;
            this.madeOnReadings = madeOnReadings;
            madeOn = request.MadeOn is { } dir
                ? request.Bodies.FirstOrDefault(b => string.Equals(b.Dir, dir, StringComparison.OrdinalIgnoreCase))
                : null;
            this.note = note;
            pieceOptions = piece.Options.Select(o => (string?)o.Option).ToList();

            var clock = System.Diagnostics.Stopwatch.StartNew();
            int order = 0, extras = 0, unread = 0;
            // Every option until one reads, not the first few: a men's shirt lists "Type M", "TBSE-Q" and two
            // Thicclanders fits — none on an installed body — before its TBSE ones.
            foreach (var (option, file) in piece.Options)
            {
                ct.ThrowIfCancellationRequested();
                if (Primary != null && extras >= MostCandidates)
                {
                    unread++;
                    continue;
                }
                // Past the first readable one, every option tried counts, read or not: a mod of many unreadable fits
                // must not detect them all.
                if (Primary != null) extras++;
                var c = Read(option, file, order++);
                if (c == null) continue;
                if (Primary == null)
                {
                    Primary = c;
                    Choices.Add(c);
                    continue;
                }
                // Read as the very size another already was, rigged alike: it would only tie with it, and lose on the
                // author's order — unless its own skin sits nearer that size (#152), when it stands for it instead.
                // Rigged otherwise, it is kept: a target rigged like it chooses among those alone. So is one that sits
                // on that body where the other does not (KeepsBoth): the other is passed over.
                var (action, index) = SameSize(Choices.Select(Entry).ToList(), Entry(c), !BodyRetarget.Tuned.NoNearerTwin);
                if (action == SameSizeAction.Replace)
                {
                    var old = Choices[index];
                    note($"{old.Name} reads as the same size as {c.Name}, whose skin sits nearer it (own body "
                         + $"{c.OwnFit!.Value * 1000f:0.0} mm against {old.OwnFit!.Value * 1000f:0.0} mm): {c.Name} measured in its place");
                    Choices[index] = c;
                    if (ReferenceEquals(old, Primary)) Primary = c;
                    continue;
                }
                if (action == SameSizeAction.Drop)
                {
                    note($"{c.Name} reads as the same size as {Choices[index].Name}; not measured apart");
                    continue;
                }
                Choices.Add(c);
            }
            if (Primary == null && setAside.Count > 0)
            {
                nothingPlaced = true;
                string best = BestAside(setAside.Select(a => (a.Key, a.Value.Read, a.Value.Of.Order)));
                Choices.Add(Primary = Force(best));
            }
            note($"{Choices.Count} of the author's {piece.Options.Count} sizes read as sources in {clock.ElapsedMilliseconds} ms"
                 + (unread > 0 ? $"; {unread} more left unread" : ""));
        }

        /// <summary>The option giving <paramref name="file"/>, read now if it was not: a follower's lead chose it.</summary>
        public Candidate? ByFile(string? option, string file)
        {
            string key = RefitCore.Normal(file);
            var c = byFile.TryGetValue(key, out var known) ? known : Read(option, file, int.MaxValue);
            return c == null && nothingPlaced && setAside.ContainsKey(key) ? Force(key) : c;
        }

        /// <summary>
        /// A file put on the "Made on" body though its skin did not place it (<see cref="ForcedOn"/>). Once per file.
        /// </summary>
        private Candidate Force(string key)
        {
            var (c, read) = setAside[key];
            var body = madeOn!;
            var forced = ForcedOn(namesGiving(c.File), request.MadeOnSize, read,
                                  SupportedBodies.MadeOnTable(body, followsChest ? "_top" : slot, race, c.Yas), body.Catalog,
                                  slot, race, followsChest);
            string by = forced.By switch
            {
                ForcedBy.Name => "by its name",
                ForcedBy.Chosen => "by the size chosen",
                _ => "by best guess",
            };
            note($"{c.Name}: none of the piece's sizes could be placed on {body.Name}; put there {by} as {forced.On.Label} ({forced.How})");
            if (forced.TableLegs)
            {
                (c.SourceLegs, c.LegsRead) = (forced.Legs, true);
                if (slot == "_top" && request.LegsFrom != null)
                    note($"{c.Name}: --legs-from not applied: nothing to read its hem by, its hem's legs are the table's"
                         + $" ({forced.Legs?.Label ?? "none"})");
            }
            var pick = new AutoRefitDecisions.Pick(body.Dir, forced.On, Confidence.Guess, read.NearestByCloth);
            Place(c, read with { Pick = pick });
            c.Forced = forced.By;
            AsReadOnMadeOn[ReadingKey(c.File, slot, race, preferred, body.Dir)] = read with { Pick = pick };
            return byFile[key] = c;
        }

        /// <summary>A size's source, as it was read or placed.</summary>
        private void Place(Candidate c, SourceReading read)
        {
            c.Pick = read.Pick!;
            c.Entry = request.Bodies.First(b => string.Equals(b.Dir, c.Pick.Dir, StringComparison.OrdinalIgnoreCase));
            c.SourcePath = c.Entry.Catalog.PathOf(c.Pick.Option);
            c.ReadByMadeOn = read.ReadByMadeOn;
            c.MisfitMm = read.ReadByMadeOn ? MadeOnMisfitMm(slot) : SizeSetRefit.MisfitMm;
            c.OtherBody = WarnsOtherBody(request.MadeOn, slot, read);
        }

        private Candidate? Read(string? option, string file, int order)
        {
            string key = RefitCore.Normal(file);
            if (byFile.TryGetValue(key, out var known)) return known;
            Candidate? c = null;
            try
            {
                string path = BodySizeCatalog.ResolveCaseInsensitive(root, file);
                if (System.IO.File.Exists(path))
                {
                    byte[] bytes = System.IO.File.ReadAllBytes(path);
                    if (ModelPartReader.Read(bytes) is { } garment)
                    {
                        var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);
                        c = new Candidate(option, file, bytes, garment, bones, order);
                        string reading = ReadingKey(file, slot, race, preferred);
                        if (readings.TryGetValue(reading, out var pick))
                            note($"{file} was read before in this run");
                        else
                            readings[reading] = pick = RefitCore.DetectSource(garment, bones, slot, race, mods, preferred,
                                                                              request.KnownBody, note);
                        var (asked, on) = (c, (SourceReading?)null);
                        var use = UseOf(pick, request.MadeOn, () => on = ReadMadeOn(asked, file, pick));
                        var read = use == SourceUse.Automatic ? new SourceReading(pick, false, null)
                                                              : on ?? new SourceReading(null, false, null);
                        AsRead[reading] = use == SourceUse.Automatic ? pick : null;
                        if (on != null && use != SourceUse.Automatic)
                            AsReadOnMadeOn[ReadingKey(file, slot, race, preferred, request.MadeOn)] = on;
                        if (read.Fit is { } fit) Fits.Add(fit);
                        if (use == SourceUse.SetAside) setAside[key] = (c, read);
                        if (use is SourceUse.SetAside or SourceUse.Nothing)
                            c = null;
                        else
                        {
                            Place(c, read);
                            // Placed by name: its hem's legs are the table's, the garment having nothing to read them by.
                            if (read.Trusted is { } trusted)
                            {
                                (c.Trusted, c.SourceLegs, c.LegsRead) = (trusted, trusted.Legs, true);
                                // --legs-from pins a hem READ from the garment; one placed by name keeps the table's legs.
                                if (slot == "_top" && request.LegsFrom != null)
                                    note($"{c.Name}: --legs-from not applied: placed by name, its hem's legs are the table's"
                                         + $" ({trusted.Legs?.Label ?? "none"})");
                            }
                            if (c.OtherBody)
                                note($"{c.Name}: read as made on {c.Entry.Name} ({c.Pick!.Confidence}), not on the body chosen "
                                     + "under Made on; sized from it as read");
                        }
                    }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                note($"{option ?? file} could not be read: {e.Message}");
                c = null;
            }
            return byFile[key] = c;
        }

        /// <summary>A file on the "Made on" body: read by its skin, once a run, or placed by this piece's own option name —
        /// one file can be both a follower and a piece of its own (Equinox's legs).</summary>
        private SourceReading ReadMadeOn(Candidate c, string file, AutoRefitDecisions.Pick? auto)
        {
            if (madeOn == null)
            {
                MadeOnMissing = true;
                note($"{c.Name}: \"{request.MadeOn}\", chosen under Made on, is not installed");
                return new SourceReading(null, true, null);
            }
            var read = SkinReading(request, madeOn, file, slot, race, preferred, auto, madeOnReadings,
                                   () => (c.Garment, c.Bones), c.Name, note)!;
            return read.Bare is { } bare
                ? PlaceByName(madeOn, slot, race, c.Name, note, c.Option, c.Yas, followsChest, bare, pieceOptions,
                              request.MadeOnSize) with { Nearest = read.Nearest, NearestByCloth = read.NearestByCloth,
                                                         NearestOff = read.NearestOff, OwnPoints = read.OwnPoints,
                                                         OwnShare = read.OwnShare }
                : read;
        }
    }

    /// <summary>
    /// Which of a piece's files is put on the "Made on" body when none could be placed: the one whose skin lies nearest one
    /// of its sizes, then the least far off it, then the author's first. One read off its cloth comes after any read off its
    /// skin, and one nothing says anything of last.
    /// </summary>
    internal static string BestAside(IEnumerable<(string Key, SourceReading Read, int Order)> aside)
        => aside.OrderBy(a => a.Read.Nearest == null ? 2 : a.Read.NearestByCloth ? 1 : 0)
                .ThenBy(a => a.Read.Nearest?.Rms ?? 0f)
                .ThenBy(a => a.Read.NearestOff ?? float.MaxValue)
                .ThenBy(a => a.Order)
                .First().Key;

    /// <summary>What a size was put on the "Made on" body by, when its skin did not place it there.</summary>
    internal enum ForcedBy
    {
        /// <summary>The nearest size, the body's M, or its first.</summary>
        Guess,
        /// <summary>The size every option giving its file names.</summary>
        Name,
        /// <summary>The size chosen beside the body (<see cref="Request.MadeOnSize"/>).</summary>
        Chosen,
    }

    /// <summary>Where a size is put (<see cref="ForcedOn"/>).</summary>
    /// <param name="Legs">With <paramref name="TableLegs"/>, the legs a chest's hem sits on; null leaves the hips.</param>
    /// <param name="TableLegs">Its hem's legs are the table's, the garment having nothing to read them by.</param>
    /// <param name="How">For the log.</param>
    internal readonly record struct Forcing(BodyOption On, BodyOption? Legs, bool TableLegs, ForcedBy By, string How);

    /// <summary>
    /// Which size of the "Made on" body a file is put on when no size of its piece could be placed: the one its option
    /// names say, then the one chosen, both being somebody's word where its skin had none to take; then the one its skin
    /// lies nearest, the body's M, and its first.
    /// </summary>
    /// <param name="names">Every author's option giving the file. They count only when all say one size: a file Small and
    /// Large share says neither.</param>
    /// <param name="table">The body's sizes for the piece; the chest's for legs following one (<see cref="TrustOn"/>).</param>
    internal static Forcing ForcedOn(IReadOnlyList<string> names, string? madeOnSize, SourceReading read,
                                     SupportedBodies.Body? table, BodySizeCatalog madeOn, string slot, string race,
                                     bool followsChest)
    {
        TrustedSize? Named(string? name) => TrustOn(name, table, madeOn, slot, race, followsChest).Trusted;
        bool bare = ByName(read) || read.Nearest == null;
        Forcing On(TrustedSize size, ForcedBy by, string how) => new(size.On, bare ? size.Legs : null, bare, by, how);

        var said = names.Select(Named).ToList();
        if (said.Count > 0 && said[0] is { } first
            && said.All(s => s != null && RefitCore.Normal(s.On.Rel) == RefitCore.Normal(first.On.Rel)))
            return On(first, ForcedBy.Name, string.Join(", ", names.Select(n => $"\"{n}\"")));
        if (madeOnSize != null && Named(madeOnSize) is { } chosen) return On(chosen, ForcedBy.Chosen, madeOnSize);
        if (read.Nearest is { } nearest)
            return new(nearest.Option, null, false, ForcedBy.Guess, $"the nearest, {nearest.Rms * 1000f:F2} mm");
        return Named("M") is { } middle ? On(middle, ForcedBy.Guess, "its M")
                                        : new(madeOn.For(slot, race)[0], null, false, ForcedBy.Guess, "its first");
    }

    /// <summary>
    /// The names of every author's option of the piece's group giving it <paramref name="file"/>:
    /// <see cref="PiecesOf"/> lists a file options share once, under the first. None for a piece in no group.
    /// </summary>
    /// <param name="ours">Our own options in the group: one made for the chest carries the author's legs along.</param>
    internal static IReadOnlyList<string> NamesGiving(IReadOnlyList<PenumbraModMeta.Redirect> redirects, Piece piece,
                                                      IReadOnlySet<string> ours, string file)
    {
        if (piece.Group is not { } group) return [];
        string at = group + " / ", want = RefitCore.Normal(file), path = RefitCore.Normal(piece.GamePath);
        return redirects.Where(r => RefitCore.Normal(r.GamePath) == path && RefitCore.Normal(r.File) == want
                                    && r.Source.StartsWith(at, StringComparison.OrdinalIgnoreCase))
                        .Select(r => r.Source[at.Length..])
                        .Where(n => !ours.Contains(n))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
    }

    /// <summary>The options of a group our record says we made.</summary>
    private static HashSet<string> OurNames(string modRoot, string? group)
    {
        var record = BodyRetargetWriter.ReadRecord(modRoot);
        return new HashSet<string>(record?.Options.Where(e => string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase))
                                                  .Select(e => e.Name) ?? [],
                                   StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>"Check in game" for a size cut from one put on the "Made on" body though its skin did not place it: called
    /// a guess only when it was one.</summary>
    private static void WarnForced(RunLog runLog, string piece, Candidate c)
    {
        if (c.Forced is { } by)
            AddWarningOnce(runLog, ForcedWarning(by, piece, c.Option ?? piece, c.Entry.Name, c.Pick!.Option.Label));
    }

    internal static string ForcedWarning(ForcedBy by, string piece, string option, string madeOnName, string size)
        => string.Format(by == ForcedBy.Guess ? Strings.SizeSet.MadeOnForcedFmt : Strings.SizeSet.MadeOnForcedStatedFmt,
                         piece, option, madeOnName, size);

    /// <summary>And for a size not made because that put the author's own there: a wrong one hides a size.</summary>
    private static void WarnForcedOwn(RunLog runLog, string piece, string option, Candidate c)
    {
        if (c.Forced != null)
            AddWarningOnce(runLog, string.Format(Strings.SizeSet.MadeOnForcedOwnFmt, piece, c.Option ?? piece, option));
    }

    /// <summary>How a candidate's distance reads in the log, in millimetres.</summary>
    internal static string Describe(SourceDistance d, bool passedOver = false)
        => $"body {d.BodyP90 * 1000f:F1} mm (mean {d.BodyMean * 1000f:F1}), skin {d.SkinP90 * 1000f:F1} mm (mean {d.SkinMean * 1000f:F1})"
           + (d.OwnSkinP90 is { } own ? $", own body {own * 1000f:F1} mm" : "")
           + (passedOver ? ", passed over: its skin is off the body it was read as" : "");
}
