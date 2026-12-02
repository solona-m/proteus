using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #130 / #102: the size set's and cross-sex refit's fold count is the garment's own cloth faces turned over — a body
/// mod's extras and non-finite corners never count — and the size set's log line says that same number.
/// </summary>
public class ClothFoldedTests
{
    private const float S = 0.03f;   // 3 cm sides: 4.5 cm² triangles, real scale

    /// <summary>One triangle of a part: corners before and after the refit.</summary>
    private sealed record Tri(string Material, Vector3[] Before, Vector3[] After, int Island = -1);

    private static Vector3[] Upright(float x) => [new(x, 0, 0), new(x + S, 0, 0), new(x, S, 0)];
    private static Vector3[] Turned(float x) => [new(x, 0, 0), new(x + S, 0, 0), new(x, -S, 0)];

    private static Tri Folded(string material, float x) => new(material, Upright(x), Turned(x));
    private static Tri Kept(string material, float x) => new(material, Upright(x), Upright(x));

    /// <summary>Each triangle its own three vertices; one part per (material, island) in first-seen order.</summary>
    private static (ModelParts Before, ModelParts After) Build(params Tri[] tris)
    {
        var before = new List<float>();
        var after = new List<float>();
        var parts = new List<(string Material, int Island, List<int> Triangles)>();
        foreach (var t in tris)
        {
            int at = before.Count / 3;
            foreach (var v in t.Before) before.AddRange([v.X, v.Y, v.Z]);
            foreach (var v in t.After) after.AddRange([v.X, v.Y, v.Z]);
            var part = parts.FirstOrDefault(p => p.Material == t.Material && p.Island == t.Island);
            if (part.Triangles == null) { part = (t.Material, t.Island, []); parts.Add(part); }
            part.Triangles.AddRange([at, at + 1, at + 2]);
        }
        ModelParts Of(List<float> positions) => new()
        {
            Positions = positions.ToArray(),
            Normals = new float[positions.Count],
            MeshSpans = [new MeshSpan(0, 0, positions.Count / 3)],
            AttributeNames = [], Min = Vector3.Zero, Max = Vector3.One,
            ShatteredSubmeshes = new Dictionary<string, int>(),
            Parts = parts.Select((p, i) => new ModelPart
            {
                Mesh = 0, Submesh = i, Island = p.Island, Label = Path.GetFileNameWithoutExtension(p.Material) + (p.Island >= 0 ? $" #{p.Island}" : ""),
                Material = p.Material, Triangles = p.Triangles.ToArray(), Ordinals = [], AttributeMask = 0,
                Min = Vector3.Zero, Max = Vector3.One, Toggleable = false,
            }).ToList(),
        };
        return (Of(before), Of(after));
    }

    private static CrossSexRefit.ClothFolds Count(params Tri[] tris)
    {
        var (b, a) = Build(tris);
        return CrossSexRefit.ClothFoldsOf(b, a);
    }

    private const string Cloth = "/mt_c0201e6255_top_a.mtrl";

    private static readonly string[] Extras =
    [
        "/mt_c0201b0001_bibopube.mtrl", "/mt_c0201b0001_betterpube.mtrl", "/mt_c0201b0001_piercings.mtrl",
        "/mt_c0201b0001_neolithe_piercings.mtrl", "/mt_c0201b0001_nails.mtrl", "/mt_c0201b0001_yatoe.mtrl",
        "/mt_c0201b0001_treaccent.mtrl", "/mt_c0201b0001_yafinger.mtrl", "/mt_c0101b0001_penis.mtrl",
        "/mt_c0201b0001_hotdog.mtrl", "/mt_c0201b0001_c.mtrl", "/mt_c1101b0001_relala.mtrl", "/mt_c0201b0001_griffes.mtrl",
    ];

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-1")]
    [Trait("Plan", "EDGE-cloth-fold-count-10")]
    public void Body_mod_extras_turned_over_are_not_folds()
    {
        var tris = new List<Tri> { Folded(Cloth, 0) };
        tris.AddRange(Extras.Select((m, i) => Folded(m, 1 + i)));
        var folds = Count(tris.ToArray());
        Assert.Equal(1, folds.Folded);
        Assert.Equal(Extras.Length, folds.SkippedNonCloth);
        Assert.Equal(0, folds.SkippedNonFiniteCloth);
        Assert.All(Extras, m => Assert.False(BodyRetarget.IsGarmentClothMaterial(m), m));
    }

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-1")]
    [Trait("Plan", "EDGE-cloth-fold-count-8")]
    public void Body_mod_underwear_is_not_cloth()
    {
        var folds = Count(Folded("/mt_c0201b0001_neolithe_undies.mtrl", 0));
        Assert.Equal(0, folds.Folded);
        Assert.Equal(1, folds.SkippedNonCloth);
    }

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-1")]
    [Trait("Plan", "EDGE-cloth-fold-count-7")]
    [Trait("Plan", "EDGE-cloth-fold-count-13")]
    public void Game_smallclothes_and_equipment_materials_are_cloth()
    {
        const string Smallclothes = "/mt_c0201e0000_top_a.mtrl", LateB = "/mt_c0201e0154_top_b.mtrl";
        Assert.Equal(2, Count(Folded(Smallclothes, 0), Folded(LateB, 1)).Folded);
        Assert.True(BodyRetarget.IsGarmentClothMaterial(Smallclothes));
        Assert.True(BodyRetarget.IsGarmentClothMaterial(LateB));
    }

    [Fact]
    [Trait("Plan", "EDGE-cloth-fold-count-9")]
    public void Body_skin_is_not_cloth()
    {
        string[] skins = ["/mt_c0201b0001_bibo.mtrl", "/mt_c0201b0001_b.mtrl", "/mt_c0201b0001_a.mtrl", "/mt_c0201b0001_eve.mtrl"];
        var folds = Count(skins.Select((m, i) => Folded(m, i)).ToArray());
        Assert.Equal(0, folds.Folded);
        Assert.Equal(skins.Length, folds.SkippedNonCloth);
        Assert.All(skins, m => Assert.False(BodyRetarget.IsGarmentClothMaterial(m), m));
    }

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-2")]
    [Trait("Plan", "EDGE-cloth-fold-count-1")]
    public void Nan_corner_after_is_not_a_fold()
    {
        var after = Turned(0);
        after[2] = new Vector3(float.NaN, 0, 0);
        var folds = Count(new Tri(Cloth, Upright(0), after));
        Assert.Equal(0, folds.Folded);
        Assert.Equal(1, folds.SkippedNonFiniteCloth);
        Assert.Equal(["mt_c0201e6255_top_a"], folds.NonFiniteParts);
    }

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-2")]
    [Trait("Plan", "EDGE-cloth-fold-count-2")]
    public void Infinite_corner_after_is_not_a_fold()
    {
        var plus = Turned(0);
        plus[1] = new Vector3(float.PositiveInfinity, 0, 0);
        var minus = Turned(1);
        minus[0] = new Vector3(0, float.NegativeInfinity, 0);
        var folds = Count(new Tri(Cloth, Upright(0), plus), new Tri(Cloth, Upright(1), minus));
        Assert.Equal(0, folds.Folded);
        Assert.Equal(2, folds.SkippedNonFiniteCloth);
    }

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-2")]
    [Trait("Plan", "EDGE-cloth-fold-count-3")]
    public void Non_finite_corner_before_is_not_a_fold()
    {
        var before = Upright(0);
        before[0] = new Vector3(float.NaN, float.NaN, float.NaN);
        var folds = Count(new Tri(Cloth, before, Turned(0)));
        Assert.Equal(0, folds.Folded);
        Assert.Equal(1, folds.SkippedNonFiniteCloth);
    }

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-3")]
    [Trait("Plan", "EDGE-cloth-fold-count-4")]
    public void Collapsed_cloth_face_still_counts()
    {
        var point = new[] { new Vector3(0.1f, 0.1f, 0), new Vector3(0.1f, 0.1f, 0), new Vector3(0.1f, 0.1f, 0) };
        var line = new[] { new Vector3(0, 0, 0), new Vector3(S, 0, 0), new Vector3(2 * S, 0, 0) };
        Assert.Equal(1, Count(new Tri(Cloth, Upright(0), point)).Folded);
        Assert.Equal(1, Count(new Tri(Cloth, Upright(0), line)).Folded);
    }

    [Fact]
    [Trait("Plan", "EDGE-cloth-fold-count-5")]
    public void Tiny_authored_cloth_face_is_not_judged()
    {
        const float s = 0.001f;   // 1 mm sides: 0.5 mm²
        var folds = Count(new Tri(Cloth, [new(0, 0, 0), new(s, 0, 0), new(0, s, 0)], [new(0, 0, 0), new(s, 0, 0), new(0, -s, 0)]));
        Assert.Equal(new CrossSexRefit.ClothFolds(0, 0, 0, []).Folded, folds.Folded);
        Assert.Equal(0, folds.SkippedNonCloth + folds.SkippedNonFiniteCloth);
    }

    [Fact]
    [Trait("Plan", "EDGE-cloth-fold-count-6")]
    public void Island_parts_are_skipped()
    {
        var folds = Count(new Tri(Cloth, Upright(0), Turned(0), Island: 0));
        Assert.Equal(0, folds.Folded);
        Assert.Equal(0, folds.SkippedNonCloth + folds.SkippedNonFiniteCloth);
    }

    private static Tri[] Mix()
    {
        var nan = Turned(5);
        nan[1] = new Vector3(float.NaN, 0, 0);
        const float t = 0.001f;
        return
        [
            Folded(Cloth, 0), Folded(Cloth, 1), Kept(Cloth, 2), Folded("/mt_c0201e0279_dwn_a.mtrl", 3),
            Folded("/mt_c0201b0001_bibopube.mtrl", 4), Kept("/mt_c0201b0001_bibo.mtrl", 6),
            new(Cloth, Upright(5), nan),
            new(Cloth, [new(0, 0, 0), new(t, 0, 0), new(0, t, 0)], [new(0, 0, 0), new(t, 0, 0), new(0, -t, 0)]),
            new(Cloth, Upright(7), Turned(7), Island: 2),
        ];
    }

    [Fact]
    [Trait("Plan", "EDGE-cloth-fold-count-12")]
    public void Where_names_only_counted_faces()
    {
        var (b, a) = Build(Mix());
        var said = new List<string>();
        var folds = CrossSexRefit.ClothFoldsOf(b, a, said.Add);
        Assert.Equal(folds.Folded, said.Count);
        Assert.Equal(3, said.Count);
        Assert.All(said, l => Assert.True(l.StartsWith("mt_c0201e6255_top_a:", StringComparison.Ordinal)
                                          || l.StartsWith("mt_c0201e0279_dwn_a:", StringComparison.Ordinal), l));
    }

    [Fact]
    [Trait("Plan", "EDGE-cloth-fold-count-16")]
    public void Skips_add_up()
    {
        var folds = Count(Mix());
        const int keptCloth = 1, tinyCloth = 1, walked = 8;   // the island part is not walked
        Assert.Equal(walked, folds.Folded + keptCloth + folds.SkippedNonCloth + folds.SkippedNonFiniteCloth + tinyCloth);
        Assert.Equal((3, 2, 1), (folds.Folded, folds.SkippedNonCloth, folds.SkippedNonFiniteCloth));
    }

    /// <summary>
    /// The byte overload says what it skipped at Debug and warns on cloth at a non-finite place, naming the part; its
    /// return equals ClothFoldsOf's. A hand-made plan whose edit gives one cloth vertex a NaN delta, read through the
    /// same inflate the plan's measurement uses.
    /// </summary>
    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-7")]
    [Trait("Plan", "EDGE-cloth-fold-count-16")]
    public void Skips_are_said_and_non_finite_cloth_warns()
    {
        var garment = SyntheticModel.Build([],
            new SyntheticModel.Mesh(Cloth, new SyntheticModel.Sub(0, Islands: 2, TrianglesPerIsland: 1)),
            new SyntheticModel.Mesh("/mt_c0201b0001_bibopube.mtrl", new SyntheticModel.Sub(0, Islands: 1, TrianglesPerIsland: 1, OffsetY: 3f)));
        var parts = ModelPartReader.Read(garment)!;
        int vertices = parts.Positions.Length / 3;

        BodyRetarget.Planned PlanWith(int nanAt)
        {
            var delta = new SecondSkinWriter.Vec3[vertices];
            if (nanAt >= 0) delta[nanAt] = new SecondSkinWriter.Vec3(float.NaN, 0f, 0f);
            return new BodyRetarget.Planned(new RetargetEdit(parts.MeshSpans, delta, new SecondSkinWriter.Vec3[vertices]), garment,
                                            new BodyRetarget.Report(0, 0, 0, 0, 0, 0f, 0f, 0, false));
        }

        // A NaN delta on the first cloth vertex.
        var nanPlan = PlanWith(0);
        var inflated = ModelPartReader.Read(MeshVolumeService.Inflate(garment, nanPlan.Edit).Model)!;
        bool reached = float.IsNaN(inflated.Positions[0]);
        var debug = new List<string>();
        var warn = new List<string>();
        int folded = CrossSexRefit.ClothFolded(garment, nanPlan, null, debug.Add, warn.Add);
        var folds = CrossSexRefit.ClothFoldsOf(garment, nanPlan);
        Assert.Equal(folds.Folded, folded);
        var line = Assert.Single(debug);
        Assert.Equal($"cloth folds: {folds.Folded} counted; skipped {folds.SkippedNonCloth} non-cloth triangles, "
                     + $"{folds.SkippedNonFiniteCloth} cloth triangles with a non-finite corner", line);
        Assert.Equal(1, folds.SkippedNonCloth);
        if (reached)
        {
            Assert.Equal(1, folds.SkippedNonFiniteCloth);
            Assert.Contains(folds.NonFiniteParts.Single(), Assert.Single(warn));
            Assert.StartsWith("cloth folds: 1 cloth triangles with a non-finite corner left uncounted (", warn[0]);
        }
        else
        {
            // The inflate did not carry the NaN: the non-finite case through the ModelParts overload instead.
            var after = ModelPartReader.Read(garment)!;
            after.Positions[0] = float.NaN;
            var byParts = CrossSexRefit.ClothFoldsOf(ModelPartReader.Read(garment)!, after);
            Assert.Equal(1, byParts.SkippedNonFiniteCloth);
        }

        // A finite edit: the Debug line, no Warning.
        debug.Clear();
        warn.Clear();
        CrossSexRefit.ClothFolded(garment, PlanWith(-1), null, debug.Add, warn.Add);
        Assert.Single(debug);
        Assert.Empty(warn);
    }

    private static string ProteusDir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    [Fact]
    [Trait("Plan", "AC-cloth-fold-count-4")]
    [Trait("Plan", "AC-cloth-fold-count-5")]
    [Trait("Plan", "EDGE-cloth-fold-count-17")]
    public void Size_set_lines_print_the_reported_count()
    {
        string chest = File.ReadAllText(Path.Combine(ProteusDir(), "Services", "SizeSet", "SizeSetRefit.cs"));
        string ends = File.ReadAllText(Path.Combine(ProteusDir(), "Services", "SizeSet", "SizeSetRefit.Ends.cs"));
        const string ChestLine = "onto {1} (moved up to {2:F1} mm, {3} folded; skin {4} added, \"\n"
                               + "                              + \"{5} cut; the solve left {6} welded triangles turned)\", piece.Label, option,\n"
                               + "                                plan.Report.WorstMove * 1000f, folded,\n"
                               + "                                plan.Report.Swap?.Added ?? 0, plan.Report.Swap?.Cut ?? 0, plan.Report.Folded);";
        string c = chest.Replace("\r", "");
        int line = c.IndexOf(ChestLine, StringComparison.Ordinal);
        Assert.True(line >= 0, "the chest line passes the cloth count at {3} and the solver's at {6}");
        int count = c.LastIndexOf("int folded = CrossSexRefit.ClothFolded(chosen.Bytes, plan,", line, StringComparison.Ordinal);
        Assert.True(count >= 0 && line - count < 800, "the cloth count is made just before the chest line");

        string e = ends.Replace("\r", "");
        Assert.Contains("by its {2} (moved up to {3:F1} mm, the seam stretched \"\n"
                        + "                              + \"up to {4:F1} mm over {5} edges, {6} folded; the solve left {7} welded triangles turned)\",\n"
                        + "                                piece.Label, option, limb, plan.Report.WorstMove * 1000f, stretched * 1000f, seamEdges,\n"
                        + "                                folded, plan.Report.Folded);", e);
        int endsCount = e.IndexOf("int folded = CrossSexRefit.ClothFolded(from.Bytes, plan,", StringComparison.Ordinal);
        Assert.True(endsCount >= 0 && endsCount < e.IndexOf("{6} folded; the solve left {7}", StringComparison.Ordinal));
        Assert.DoesNotContain("triangles left folded", c + e);
        Assert.DoesNotContain("by its {2} (moved up to", c);
        Assert.DoesNotContain("onto {1} (moved up to", e);
    }
}
