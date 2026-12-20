using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The skin gate a garment kept on its own body passes through before another part goes onto another body
/// (<see cref="KeptOnOwnSkin.Claim"/>): synthetic models only. A body here is a skin surface whose lowest point is at
/// Y = 10, so its waist line is 10 − <see cref="KeptOnOwnSkin.WaistBand"/>.
/// </summary>
public class KeptOnOwnSkinTests
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl";
    private const string Cloth = "/mt_c0201e6057_top_a.mtrl";

    /// <summary>A flat triangle whose centroid lies at <paramref name="y"/>, at depth <paramref name="z"/>.</summary>
    private static (float, float, float)[] Tri(float y, float z = 0f, float x = 0f)
        => [(x - 0.1f, y - 0.01f, z), (x + 0.1f, y - 0.01f, z), (x, y + 0.02f, z)];

    private static byte[] Model(params (string Material, (float, float, float)[] Corners)[] meshes)
        => SyntheticModel.Build([], meshes.Select(m => new SyntheticModel.Mesh(m.Material, new SyntheticModel.Sub(0, Corners: m.Corners)))
                                          .ToArray());

    /// <summary>A chest body: skin from its lowest point, Y = 10, up to 11, far from the garment (z = 5).</summary>
    private static byte[] Chest() => Model((Skin, [.. Tri(10.01f, 5f), .. Tri(10.5f, 5f), .. Tri(10.98f, 5f)]));

    /// <summary>A legs body, far below and away from everything.</summary>
    private static byte[] Legs() => Model((Skin, [.. Tri(2f, 9f), .. Tri(5f, 9f), .. Tri(8f, 9f)]));

    private static ModelParts Read(byte[] m) => ModelPartReader.Read(m)!;

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void Skin_above_the_waist_band_is_not_below_the_waist()
        => Assert.Equal(0, KeptOnOwnSkin.SkinBelowWaist(Read(Model((Skin, Tri(10.5f)), (Cloth, Tri(3f)))), Read(Chest())));

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void Skin_in_the_waist_band_is_not_counted()
        => Assert.Equal(0, KeptOnOwnSkin.SkinBelowWaist(Read(Model((Skin, [.. Tri(10.5f), .. Tri(9.96f), .. Tri(10.05f)]))), Read(Chest())));

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void One_skin_triangle_below_the_waist_line_is_counted()
        => Assert.Equal(1, KeptOnOwnSkin.SkinBelowWaist(Read(Model((Skin, [.. Tri(10.5f), .. Tri(9.5f)]))), Read(Chest())));

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void Cloth_below_the_waist_line_is_not_skin()
        => Assert.Equal(0, KeptOnOwnSkin.SkinBelowWaist(Read(Model((Skin, Tri(10.5f)), (Cloth, [.. Tri(9.5f), .. Tri(3f)]))), Read(Chest())));

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void A_garment_whose_skin_stays_in_its_chest_lets_its_legs_go()
    {
        var a = KeptOnOwnSkin.Claim(Model((Skin, [.. Tri(10.5f), .. Tri(9.96f)]), (Cloth, Tri(3f))), "_top", Chest(), "_dwn", Legs());
        Assert.Equal(new KeptOnOwnSkin.ClaimAnswer(false, null), a);
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-28")]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void A_garment_with_one_skin_triangle_below_the_waist_holds_its_legs_whatever_the_span_rule_says()
    {
        // Far from both made-for bodies (z = 0 against 5 and 9): the span rule gives the legs nothing, as on Black Ivy.
        byte[] garment = Model((Skin, [.. Tri(10.5f), .. Tri(9.5f)]));
        Assert.DoesNotContain("_dwn", KeptOnOwnSkin.SpannedSlots(Read(garment), [("_top", Read(Chest())), ("_dwn", Read(Legs()))]));
        Assert.Equal(new KeptOnOwnSkin.ClaimAnswer(true, null), KeptOnOwnSkin.Claim(garment, "_top", Chest(), "_dwn", Legs()));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    public void Skin_lying_on_the_legs_body_alone_is_claimed_by_the_span_rule()
    {
        // The garment's skin lies on the legs body (z = 9) only.
        byte[] garment = Model((Skin, [.. Tri(5f, 9f), .. Tri(8f, 9f)]));
        Assert.Contains("_dwn", KeptOnOwnSkin.SpannedSlots(Read(garment), [("_top", Read(Chest())), ("_dwn", Read(Legs()))]));
        Assert.True(KeptOnOwnSkin.Claim(garment, "_top", Chest(), "_dwn", Legs()).Claims);
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void Island_parts_are_not_counted_twice()
    {
        // Two separate skin triangles below the line: the reader lists the submesh whole and each island apart.
        var garment = Read(Model((Skin, [.. Tri(9.5f), .. Tri(8f, 0f, 3f)])));
        Assert.Contains(garment.Parts, p => p.Island >= 0);
        Assert.Equal(2, KeptOnOwnSkin.SkinBelowWaist(garment, Read(Chest())));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    public void Skin_wholly_on_the_chest_body_spans_only_the_chest()
    {
        byte[] garment = Model((Skin, [.. Tri(10.5f, 5f), .. Tri(10.98f, 5f)]));
        Assert.Equal(["_top"], KeptOnOwnSkin.SpannedSlots(Read(garment), [("_top", Read(Chest())), ("_dwn", Read(Legs()))]));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    [Trait("Plan", "EDGE-keep-own-body-22")]
    public void A_chest_skin_mesh_with_enough_of_it_only_on_the_legs_spans_the_legs_too()
    {
        // One mesh: 9 vertices on the chest body, 3 (25%, over the 5% share) on the legs body alone.
        byte[] garment = Model((Skin, [.. Tri(10.01f, 5f), .. Tri(10.5f, 5f), .. Tri(10.98f, 5f), .. Tri(5f, 9f)]));
        var spanned = KeptOnOwnSkin.SpannedSlots(Read(garment), [("_top", Read(Chest())), ("_dwn", Read(Legs()))]);
        Assert.Equal(new[] { "_dwn", "_top" }, spanned.OrderBy(s => s, System.StringComparer.Ordinal));
        Assert.True(KeptOnOwnSkin.Claim(garment, "_top", Chest(), "_dwn", Legs()).Claims);
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    public void Seam_vertices_on_both_bodies_span_nothing_more()
    {
        // The legs body shares the chest body's triangle at 10.5: the garment's vertices there are on both, none on the legs alone.
        byte[] chest = Model((Skin, [.. Tri(10.5f, 5f), .. Tri(10.98f, 5f)]));
        byte[] legs = Model((Skin, [.. Tri(10.5f, 5f), .. Tri(5f, 9f)]));
        byte[] garment = Model((Skin, [.. Tri(10.98f, 5f), .. Tri(10.5f, 5f)]));
        Assert.Equal(["_top"], KeptOnOwnSkin.SpannedSlots(Read(garment), [("_top", Read(chest)), ("_dwn", Read(legs))]));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    public void Cloth_on_the_legs_body_spans_nothing()
    {
        byte[] garment = Model((Skin, Tri(10.5f, 5f)), (Cloth, [.. Tri(5f, 9f), .. Tri(8f, 9f)]));
        Assert.Equal(["_top"], KeptOnOwnSkin.SpannedSlots(Read(garment), [("_top", Read(Chest())), ("_dwn", Read(Legs()))]));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void A_made_for_chest_with_a_non_finite_point_is_an_error()
    {
        byte[] chest = Model((Skin, [.. Tri(10.5f, 5f), (0f, float.NaN, 5f), (0.1f, 10f, 5f), (0f, 10.1f, 5f)]));
        var a = KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_top", chest, "_dwn", Legs());
        Assert.False(a.Claims && a.Error == null);
        Assert.NotNull(a.Error);
    }

    public static TheoryData<string> Unreadable => new() { "null", "empty", "garbage" };

    private static byte[]? Bad(string kind) => kind switch
    {
        "null" => null,
        "empty" => [],
        _ => [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16],
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void An_unreadable_garment_is_an_error_never_a_lift(string kind)
        => AssertError(KeptOnOwnSkin.Claim(Bad(kind), "_top", Chest(), "_dwn", Legs()));

    [Theory]
    [MemberData(nameof(Unreadable))]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void An_unreadable_made_for_chest_is_an_error_never_a_lift(string kind)
        => AssertError(KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_top", Bad(kind), "_dwn", Legs()));

    [Theory]
    [MemberData(nameof(Unreadable))]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void An_unreadable_made_for_part_is_an_error_never_a_lift(string kind)
        => AssertError(KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_top", Chest(), "_dwn", Bad(kind)));

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void A_vertex_less_file_is_an_error_never_a_lift()
    {
        byte[] empty = SyntheticModel.Build([]);
        Assert.True(ModelPartReader.Read(empty) is not { Positions.Length: >= 3 }, "the fixture must have no vertex");
        AssertError(KeptOnOwnSkin.Claim(empty, "_top", Chest(), "_dwn", Legs()));
        AssertError(KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_top", empty, "_dwn", Legs()));
        AssertError(KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_top", Chest(), "_dwn", empty));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void A_garment_led_by_another_part_than_its_chest_is_held()
        => Assert.Equal(new KeptOnOwnSkin.ClaimAnswer(true, null),
                        KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_dwn", Chest(), "_top", Legs()));

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-24")]
    public void The_garments_own_part_asked_as_moved_is_an_error()
        => AssertError(KeptOnOwnSkin.Claim(Model((Skin, Tri(10.5f))), "_top", Chest(), "_top", Chest()));

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    public void The_gates_waist_band_is_the_measures()
        => Assert.Equal(MultiBodyMeasure.WaistBand, KeptOnOwnSkin.WaistBand);

    private static void AssertError(KeptOnOwnSkin.ClaimAnswer a)
    {
        Assert.False(a.Claims && a.Error == null, "an error must not read as an answer");
        Assert.False(string.IsNullOrEmpty(a.Error), "fails closed: an error, held");
    }
}
