using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using CheapLoc;
using XivLiveMesh;
using Vec3 = Proteus.Services.SecondSkinWriter.Vec3;

namespace Proteus.Services;

/// <summary>
/// Turns a garment the game only ships for one race into a model of another — what TexTools does when its metadata
/// editor adds a race to an item.
/// <para/>
/// Most of the game's boots, and much else, exist only as Midlander male models. Everyone else wears them through the
/// EQDP fall-through: the set says "no model for this race", the game loads <c>c0101…</c> and bends it onto the wearer
/// at draw time with <c>human.pbd</c>'s per-bone matrices. Body size cannot fit a woman's garment from a man's model —
/// it would measure it against men's bodies and save it where men would wear it — so it first does here, once and
/// offline, exactly the bend the game would do: the same deformer chain, blended by the same weights. The result is
/// saved under the wearer's own race with an EQDP entry that says the model now exists.
/// <para/>
/// The other way round too. Racial gear — Au Ra's Auri set — exists ONLY as the wearer's race's model, and body mods
/// ship no bodies of that race: theirs are the shared Midlander shape, which the game bends onto her. Such a garment
/// is bent back into that shape (<see cref="Route.Down"/>), refitted between the bodies there, and the refit bent
/// forward again — what the game would draw of it had it been a Midlander model — and saved where it was drawn from.
/// <para/>
/// And down for good (<see cref="Route.Lowered"/>): a Highlander man's model made a Midlander man's, the race his falls
/// through to. Bent down as the shared-shape route bends it, but kept there and saved at the Midlander path with its own
/// EQDP entry, beside the Highlander model rather than over it.
/// </summary>
internal static partial class RacialModelBake
{
    /// <summary>
    /// Which way a garment goes before it is refitted, and back after.
    /// </summary>
    /// <param name="Drawn">The race of the model the game draws on the wearer.</param>
    /// <param name="To">The race it is refitted as; 0 for none — refitted as drawn.</param>
    /// <param name="Down">Up (<c>false</c>): a model baked into a race that falls through to it, saved there with an EQDP
    /// entry. Down: a racial model bent back into its shared shape, the refit bent forward again and saved where it was
    /// drawn.</param>
    /// <param name="Lowered">With <paramref name="Down"/> false: a model bent into a race IT falls through to (a
    /// Highlander's into a Midlander's), as down bends it, and saved there as up saves — at that race's path, with its
    /// EQDP entry. Never with <paramref name="Down"/>; only a race picked in "Refit for" makes one.</param>
    internal readonly record struct Route(ushort Drawn, ushort To, bool Down, bool Lowered = false)
    {
        public static Route None => default;

        public bool Any => To != 0;

        /// <summary>
        /// Body mods' own bones are bent as the standard bones they stand in for (<see cref="UvBakeBones.Alias"/>): a
        /// refit picked for the other sex, whose garment and made-for bodies ride TBSE's earring nodes or Bibo+'s root
        /// across a bend no game race ever takes. Set by <see cref="OtherRaceRefit.Resolve"/> alone; the automatic route
        /// bends exactly as before.
        /// </summary>
        public bool ByAlias { get; init; }

        /// <summary>Drawn and refitted-for races are of different sexes.</summary>
        public bool CrossesSex => Any && CrossSexRefit.CrossesSex(Drawn, To);

        private Func<string, string>? IntoAlias => ByAlias ? UvBakeBones.Alias : null;

        /// <summary>The garment is bent down into <see cref="To"/>'s shape, for good or only to be refitted there.</summary>
        public bool BendsDown => Down || Lowered;

        /// <summary>Up alone: baked into a race that falls through to the drawn one, and saved beside it.</summary>
        public bool BakesUp => Any && !Down && !Lowered;

        /// <summary>The direction, short, for keys: the same race reached another way is another model.</summary>
        public string Tag => Down ? "v" : Lowered ? "_" : "^";

        /// <summary>Up or lowered: the bake is itself a change to the model, worth saving even when the refit changed
        /// nothing else. A down route's bend there and back is not.</summary>
        public bool ChangesModel => Any && !Down;

        /// <summary>The race every body list is filtered by, as a <c>"0201"</c> code.</summary>
        public string? Race(string drawnPath) => Any ? $"{To:D4}" : BodySizeCatalog.RaceOf(drawnPath);

        /// <summary>Where a refit is saved: up or lowered, beside the drawn model under the new race; down, over it.</summary>
        public string SavePath(string drawnPath) => Any && !Down ? WithRace(drawnPath, To) : drawnPath;

        /// <summary>The EQDP entry an up or lowered route's save needs, so the game loads the new race's model; null
        /// otherwise.</summary>
        public object? Eqdp(string savePath) => Any && !Down ? Switch(savePath, To) : null;

        /// <summary>The garment as it is refitted: baked up, or bent down into the race below.</summary>
        public byte[]? Into(byte[] drawnModel, Wearer who, out string refusal)
            => BendsDown ? Unbake(drawnModel, To, Drawn, who.Pbd, who.ParentOf, out refusal, IntoAlias)
                         : Bake(drawnModel, Drawn, To, who.Pbd, who.ParentOf, out refusal, IntoAlias);

        /// <summary>
        /// A refit put back into the drawn race's shape. Up or lowered, that is only the preview — pushed onto the drawn
        /// path, the game bends it onto whoever draws that path. Down, it is the model itself, saved and previewed alike.
        /// <para/>
        /// An up route's preview is never bent by alias: the game bends it forward again from the drawn path by the bones
        /// as they are named, and only the exact inverse of that lands it where the game will.
        /// </summary>
        public byte[]? Back(byte[] refitted, Wearer who, out string refusal)
            => BendsDown ? Bake(refitted, To, Drawn, who.Pbd, who.ParentOf, out refusal, IntoAlias)
                         : Unbake(refitted, Drawn, To, who.Pbd, who.ParentOf, out refusal);
    }

    /// <summary>
    /// The shared shape to bend a racial garment down into for refitting, or 0 when it is refitted as it is: the first of
    /// its race's fall-through ancestors OF ITS SEX that <paramref name="hasBodies"/> — c1401 Au Ra women to c0201.
    /// <para/>
    /// Nothing when there are bodies of the garment's own race to refit between, nor for a race whose fall-through leaves
    /// its sex at once (Lalafell women fall to Lalafell men): a woman's garment is never refitted between men's bodies.
    /// With no ancestor known to have bodies, the last of its sex — the root every body mod of that sex is made for.
    /// </summary>
    public static ushort SharedShape(ushort garment, Func<ushort, bool> hasBodies)
    {
        if (!Playable(garment / 100) || hasBodies(Code(garment / 100))) return 0;

        ushort last = 0;
        foreach (ushort race in SameSexLine(garment))
        {
            if (hasBodies(race)) return race;
            last = race;
        }
        return last;
    }

    /// <summary>
    /// The races a garment of <paramref name="garment"/>'s race falls through to before the fall-through leaves its
    /// sex, nearest first, as codes (201 for c0201): c1401 gives c0201; c1501 gives c0901, c0101; c1201 nothing. The
    /// races <see cref="SharedShape"/> chooses among — and so the ones whose bodies are worth asking about.
    /// </summary>
    public static IEnumerable<ushort> SameSexLine(ushort garment)
    {
        int g = garment / 100;
        if (!Playable(g)) yield break;
        for (int cur = ModelRace.Fallback(g), guard = 0; cur != 0 && cur % 2 == g % 2 && guard < 8;
             cur = ModelRace.Fallback(cur), guard++)
            yield return Code(cur);
    }

    /// <summary>Who a garment is baked for: their race, their skeleton's hierarchy, and the deformer their mods resolve.</summary>
    internal sealed record Wearer(ushort Race, IReadOnlyDictionary<string, string?> Parents, PbdFile Pbd)
    {
        public string? ParentOf(string bone) => Parents.TryGetValue(bone, out var parent) ? parent : null;
    }

    /// <summary>
    /// The race to bake a garment drawn from <paramref name="garment"/>'s model into, for a wearer of
    /// <paramref name="wearer"/> — or 0 when the garment should be refitted as it is. Codes as the game numbers them
    /// (201 for c0201).
    /// <para/>
    /// Only a race the game would reach by falling through from the wearer, so the baked model replaces exactly what is
    /// drawn now. Of those, the first — nearest the wearer — that the target body mod has bodies for, because the bake
    /// has to land where the bodies it is fitted between live: a Miqo'te woman's body mod usually ships Midlander
    /// female bodies and lets the game bend them, so her garment bakes to c0201 and is bent the same way.
    /// <para/>
    /// Nothing is baked when the garment is already of the wearer's sex and the body mod covers its race: a male
    /// Highlander's c0101 boots are refitted between c0101 bodies, and the game bends both alike. Across the sexes there
    /// is no such way round it, so a woman's garment is baked even when no body mod is known yet — to the last race of
    /// her sex before the fall-through leaves it, which is the shared shape the bodies of her sex are made for.
    /// </summary>
    /// <param name="hasBodies">Whether the body mod refitted onto has bodies of exactly this race.</param>
    public static ushort Target(ushort garment, ushort wearer, Func<ushort, bool> hasBodies)
    {
        int g = garment / 100, w = wearer / 100;
        if (!Playable(g) || !Playable(w) || g == w) return 0;

        var chain = new List<int>();
        bool reached = false;
        for (int cur = w, guard = 0; cur != 0 && guard < 8; cur = ModelRace.Fallback(cur), guard++)
        {
            if (cur == g) { reached = true; break; }
            chain.Add(cur);
        }
        if (!reached) return 0;

        bool sameSex = g % 2 == w % 2;
        if (sameSex && hasBodies(Code(g))) return 0;

        int last = 0;
        foreach (int race in chain)
        {
            if (race % 2 != w % 2) continue;
            if (hasBodies(Code(race))) return Code(race);
            last = race;
        }
        return sameSex || last == 0 ? (ushort)0 : Code(last);
    }

    private static bool Playable(int n) => n is >= 1 and <= 18;

    private static ushort Code(int n) => (ushort)(n * 100 + 1);

    /// <summary>
    /// The model <paramref name="mdl"/>, authored for <paramref name="from"/>, bent onto <paramref name="to"/> the way
    /// the game bends it at draw time. Null, with the reason, when it cannot be.
    /// </summary>
    /// <param name="parentOf">The skeleton's parent of a bone: a bone the deformer does not list takes its nearest
    /// listed ancestor's matrix, as in game.</param>
    /// <param name="alias">The bone a vertex weighted to a bone is bent as, asked before the deformer is: a body mod's
    /// own bones (an earring node TBSE's legs are rigged to) would otherwise take whatever matrix their name happens to
    /// have. Null bends every bone as itself.</param>
    public static byte[]? Bake(byte[] mdl, ushort from, ushort to, PbdFile pbd, Func<string, string?> parentOf,
                               out string refusal, Func<string, string>? alias = null)
    {
        var chain = pbd.Chain(from, to);
        if (chain.Count == 0)
        {
            refusal = string.Format(ProteusLoc.Localize("Parts.Retarget.Bake.NoPath.Fmt",
                "the racial deformer has no way from c{0:D4} to c{1:D4}"), from, to);
            return null;
        }
        return Transform(mdl, [], chain, parentOf, out refusal, alias);
    }

    /// <summary>
    /// The inverse of <see cref="Bake"/>: a model of <paramref name="to"/> put back into <paramref name="from"/>'s shape,
    /// blended by ITS OWN weights. Pushed onto the <paramref name="from"/> path the game bends it forward again with
    /// those same weights, which lands every vertex back where the baked model has it — so a refit can be previewed on
    /// the character without the EQDP entry the saved one comes with.
    /// </summary>
    public static byte[]? Unbake(byte[] mdl, ushort from, ushort to, PbdFile pbd, Func<string, string?> parentOf,
                                 out string refusal, Func<string, string>? alias = null)
    {
        var chain = pbd.Chain(from, to);
        if (chain.Count == 0)
        {
            refusal = string.Format(ProteusLoc.Localize("Parts.Retarget.Bake.NoPath.Fmt",
                "the racial deformer has no way from c{0:D4} to c{1:D4}"), from, to);
            return null;
        }
        return Transform(mdl, chain, [], parentOf, out refusal, alias);
    }

    /// <summary>
    /// A model of <paramref name="from"/> made a model of <paramref name="to"/> when neither falls through to the other:
    /// bent back into the race both fall through to, then forward onto <paramref name="to"/> — an <see cref="Unbake"/>
    /// and a <see cref="Bake"/> in one pass, so the file is written once. Equal to either when the two races are on one
    /// line. What a hairstyle needs, since hair never falls through: a Miqo'te's model has to become a Midlander's.
    /// </summary>
    public static byte[]? Port(byte[] mdl, ushort from, ushort to, PbdFile pbd, Func<string, string?> parentOf,
                               out string refusal)
    {
        ushort root = CommonAncestor(from, to);
        var down = root == from ? [] : pbd.Chain(root, from);
        var up = root == to ? [] : pbd.Chain(root, to);
        if (from == to || root == 0 || (root != from && down.Count == 0) || (root != to && up.Count == 0))
        {
            refusal = string.Format(ProteusLoc.Localize("Parts.Retarget.Bake.NoPath.Fmt",
                "the racial deformer has no way from c{0:D4} to c{1:D4}"), from, to);
            return null;
        }
        return Transform(mdl, down, up, parentOf, out refusal);
    }

    /// <summary>
    /// The nearest race both <paramref name="a"/> and <paramref name="b"/> fall through to, themselves included, as a
    /// code (101 for c0101); 0 when there is none. Lalafell women and Midlander women meet at Midlander men.
    /// </summary>
    public static ushort CommonAncestor(ushort a, ushort b)
    {
        var line = new List<int>();
        for (int cur = a / 100, guard = 0; cur != 0 && guard < 8; cur = ModelRace.Fallback(cur), guard++) line.Add(cur);
        for (int cur = b / 100, guard = 0; cur != 0 && guard < 8; cur = ModelRace.Fallback(cur), guard++)
            if (line.Contains(cur)) return Code(cur);
        return 0;
    }

    /// <summary>
    /// Every vertex bent back through <paramref name="down"/> — the inverse of the blend that chain would make — then
    /// forward through <paramref name="up"/>. Either may be empty, which blends to identity: a bake has no way down, an
    /// unbake no way up.
    /// </summary>
    private static byte[]? Transform(byte[] mdl, IReadOnlyList<IReadOnlyDictionary<string, Matrix4x4>> down,
                                     IReadOnlyList<IReadOnlyDictionary<string, Matrix4x4>> up,
                                     Func<string, string?> parentOf, out string refusal,
                                     Func<string, string>? alias = null)
    {
        var parts = ModelPartReader.Read(mdl);
        var skin = ModelSkinReader.Read(mdl, null, null);
        if (parts == null || skin == null)
        {
            refusal = ProteusLoc.Localize("Parts.Retarget.Bake.Unreadable", "the model could not be read");
            return null;
        }

        // Both readers promise the same vertex order; a count that differs means one skipped a mesh the other kept,
        // and every delta after it would land on the wrong vertex.
        int count = parts.Positions.Length / 3;
        if (skin.VertexCount != count)
        {
            refusal = string.Format(ProteusLoc.Localize("Parts.Retarget.Bake.WeightMismatch.Fmt",
                "the model's vertices could not be matched to their weights ({0} against {1})"), count, skin.VertexCount);
            return null;
        }

        var lower = new Matrix4x4[skin.BoneNames.Length];
        var raise = new Matrix4x4[skin.BoneNames.Length];
        for (int j = 0; j < lower.Length; j++)
        {
            string bone = alias?.Invoke(skin.BoneNames[j]) ?? skin.BoneNames[j];
            lower[j] = PbdFile.Resolve(down, bone, parentOf);
            raise[j] = PbdFile.Resolve(up, bone, parentOf);
        }

        var edit = new Edit(parts.MeshSpans, count);
        for (int v = 0; v < count; v++)
        {
            // The blend the game's vertex shader makes, as LiveMeshPoser does it: the matrices summed by weight.
            Matrix4x4 fall = default, rise = default;
            float total = 0f;
            int o = v * SkinnedMesh.MaxInfluences;
            for (int k = 0; k < SkinnedMesh.MaxInfluences; k++)
            {
                float w = skin.BoneWeights[o + k];
                if (w <= 0f) continue;
                fall += lower[skin.BoneIndices[o + k]] * w;
                rise += raise[skin.BoneIndices[o + k]] * w;
                total += w;
            }
            if (total <= 1e-6f || !Matrix4x4.Invert(fall * (1f / total), out var back)) continue;
            var m = back * (rise * (1f / total));
            if (!Matrix4x4.Invert(m, out var inv)) continue;

            var p = new Vector3(parts.Positions[v * 3], parts.Positions[v * 3 + 1], parts.Positions[v * 3 + 2]);
            var d = Vector3.Transform(p, m) - p;
            edit.Delta[v] = new Vec3(d.X, d.Y, d.Z);
            edit.Worst = MathF.Max(edit.Worst, d.Length());

            // Row vectors: a normal goes through the inverse transpose, or a squashed limb's normals lean the wrong way.
            var n = new Vector3(parts.Normals[v * 3], parts.Normals[v * 3 + 1], parts.Normals[v * 3 + 2]);
            if (n == Vector3.Zero) continue;
            n = Vector3.TransformNormal(n, Matrix4x4.Transpose(inv));
            if (n.LengthSquared() > 1e-12f) n = Vector3.Normalize(n);
            edit.Normal[v] = new Vec3(n.X, n.Y, n.Z);
        }

        try
        {
            refusal = "";
            // Every vertex by its own bend, shape keys' spares included: each has weights of its own, which the game
            // skins it with, and carrying the base vertex's delta instead is only right for an edit that has none.
            return MeshVolumeService.Inflate(mdl, edit, carrySpares: false).Model;
        }
        catch (Exception ex)
        {
            refusal = ex.Message;
            return null;
        }
    }

    /// <summary>The bend as an edit <see cref="MeshVolumeService.Inflate"/> can write, shape keys' spares and all.</summary>
    private sealed class Edit(IReadOnlyList<MeshSpan> spans, int count) : IMeshEdit
    {
        public readonly Vec3[] Delta = new Vec3[count];
        public readonly Vec3[] Normal = new Vec3[count];

        public IReadOnlyList<MeshSpan> Spans => spans;
        public float Worst { get; set; }
        public bool Dirty => true;
        public bool WindEdited => false;
        public Vec3 DeltaAt(int vertex) => Delta[vertex];
        public Vec3 NormalAt(int vertex) => Normal[vertex];
        public float WindAt(int vertex) => 0f;
    }

    /// <summary>
    /// Draw every skin <paramref name="model"/> still carries of its own with <paramref name="body"/>'s skin material.
    /// <para/>
    /// The game names a skin material after the MODEL's race: <c>/mt_c0101b0001_b.mtrl</c> in a c0201 model loads
    /// c0201's <c>_b</c>, which is whatever the wearer's mods make of it — often nothing that loads, since a woman's
    /// body mods publish their own variant (Neolithe's <c>_bibo</c>) and leave the rest. One material that fails to
    /// load and the game draws none of the model: the refitted garment vanishes, cloth and all. The body's own skin
    /// material is the one thing sure to load, because the character's body is drawn with it.
    /// </summary>
    /// <returns>The model, and the materials renamed (none when its skin is all the body's already).</returns>
    public static byte[] SkinLikeBody(byte[] model, byte[] body, out List<string> renamed)
        => SkinLikeBody(model, [body], out renamed);

    /// <inheritdoc cref="SkinLikeBody(byte[], byte[], out List{string})"/>
    /// <param name="bodies">Every body the model was refitted onto, the lead's first: a skin material of any of them is
    /// the body's own and stays — the legs drawn from a second body keep its skin — and the rest take the lead's.</param>
    public static byte[] SkinLikeBody(byte[] model, IReadOnlyList<byte[]> bodies, out List<string> renamed)
    {
        renamed = [];
        var bodySkins = SecondSkinWriter.Parse(bodies[0]).MatNames.Where(SecondSkinWriter.IsBodySkinMaterial).ToList();
        if (bodySkins.Count == 0) return model;
        var everyBody = new HashSet<string>(bodySkins, StringComparer.Ordinal);
        foreach (var other in bodies.Skip(1))
            everyBody.UnionWith(SecondSkinWriter.Parse(other).MatNames.Where(SecondSkinWriter.IsBodySkinMaterial));

        foreach (string name in SecondSkinWriter.Parse(model).MatNames)
        {
            if (!SecondSkinWriter.IsBodySkinMaterial(name) || everyBody.Contains(name)) continue;
            model = ModelAttributeWriter.RenameMaterial(model, name, bodySkins[0]);
            renamed.Add(name);
        }
        return model;
    }

    /// <summary>An equipment model's game path with its race code changed: <c>…/c0101e6023_sho.mdl</c> to c0201.</summary>
    public static string WithRace(string gamePath, ushort race)
        => FileRace().Replace(gamePath, $"c{race:D4}");

    [GeneratedRegex(@"(?<=(?:^|/))c\d{4}(?=e\d{4}_[a-z]{3}\.mdl$)", RegexOptions.IgnoreCase)]
    private static partial Regex FileRace();

    /// <summary>
    /// The EQDP entry that makes the game load a baked model: <paramref name="race"/> now has a model of this set in
    /// this slot. Null for a path that is not an equipment model of a slot the table covers.
    /// </summary>
    public static object? Switch(string gamePath, ushort race)
    {
        if (BodySizeCatalog.SlotOf(gamePath) is not { } slot || BodyRetarget.ImcSlotName(slot) is not { } eqdpSlot)
            return null;
        if (PenumbraManipulations.ParseSetId(gamePath, 'e') is not { } set) return null;
        return PenumbraManipulations.EqdpManipulation($"{race:D4}", eqdpSlot, set);
    }
}
