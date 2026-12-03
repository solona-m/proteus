extern alias RefitCli;

using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbDefaultFiles = RefitCli::Proteus.Refit.Glb.GlbDefaultFiles;

namespace Proteus.Tests;

/// <summary>
/// The export shows the parts a pack shows in Penumbra with nobody's settings changed: an Imc toggle group's default
/// ticks are applied to its default entry mask (Orlaya's "Toggles (Body)": 1020 with Corset and Shirt ticked), and an
/// option's IMC edit counts when the group's default ticks that option, a Single default clamped to its last option.
/// Part a is the quad at x 0..1, part b the one at x 10..11, an untagged quad sits at x 20..21.
/// </summary>
public sealed partial class GlbExportTests
{
    /// <summary>An Imc toggle group shaped like Orlaya's, for e<paramref name="setId"/> Body.</summary>
    private static string ToggleGroup(string name, ulong defaultSettings, int defaultMask, int setId = 9001,
                                      params (string Name, int Mask)[] options)
    {
        if (options.Length == 0) options = [("Corset", 1), ("Shirt", 2)];
        return "{\"Type\":\"Imc\",\"Name\":" + GlbPackBuilder.Q(name) + ",\"DefaultSettings\":" + defaultSettings
             + ",\"Identifier\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":" + setId + ",\"Variant\":1,\"EquipSlot\":\"Body\"},"
             + "\"DefaultEntry\":{\"MaterialId\":1,\"DecalId\":0,\"VfxId\":0,\"MaterialAnimationId\":0,\"AttributeMask\":"
             + defaultMask + ",\"SoundId\":1},\"AllVariants\":true,\"OnlyAttributes\":true,\"Options\":["
             + string.Join(",", options.Select(o => "{\"Name\":" + GlbPackBuilder.Q(o.Name) + ",\"AttributeMask\":" + o.Mask + "}"))
             + "]}";
    }

    /// <summary>An option-level IMC edit of e9001 Body variant 1 to <paramref name="mask"/>.</summary>
    private static string ImcEdit(int mask)
        => "[{\"Type\":\"Imc\",\"Manipulation\":{\"Entry\":{\"MaterialId\":1,\"DecalId\":0,\"VfxId\":0,"
         + "\"MaterialAnimationId\":0,\"AttributeMask\":" + mask + ",\"SoundId\":0},\"ObjectType\":\"Equipment\","
         + "\"PrimaryId\":9001,\"SecondaryId\":0,\"Variant\":1,\"EquipSlot\":\"Body\",\"BodySlot\":\"Unknown\"}}]";

    /// <summary>A Single or Multi group whose options each carry the IMC edit given.</summary>
    private static string EditGroup(string type, string name, ulong defaultSettings, params (string Name, int Mask)[] options)
        => "{\"Type\":\"" + type + "\",\"Name\":" + GlbPackBuilder.Q(name) + ",\"Priority\":0,\"DefaultSettings\":"
         + defaultSettings + ",\"Options\":["
         + string.Join(",", options.Select(o => "{\"Name\":" + GlbPackBuilder.Q(o.Name) + ",\"Manipulations\":" + ImcEdit(o.Mask) + "}"))
         + "]}";

    /// <summary>The two-part top (a: atr_tv_a, b: atr_tv_b), plus an untagged quad when asked.</summary>
    private static GlbPackBuilder TwoParts(bool untagged = false)
    {
        var meshes = new List<SyntheticModel.SurfaceMesh> { Quad(TopMaterial, 0, mask: 1), Quad(TopMaterial, 10, mask: 2) };
        if (untagged) meshes.Add(Quad(TopMaterial, 20));
        return new GlbPackBuilder().File(TopMaterialPath, Material())
            .File(TopModel, Model(["atr_tv_a", "atr_tv_b"], [.. meshes]));
    }

    private int partsRun;

    /// <summary>
    /// Exit code, stdout and the triangles of each part, told apart by x at the midpoints (quantized positions land a
    /// hair off the authored 10 and 20).
    /// </summary>
    private (int Code, string Stdout, int A, int B, int Untagged) Parts(GlbPackBuilder b)
    {
        int n = ++partsRun;
        var r = Run(Pack(b, $"parts{n}.pmp"), Out($"parts{n}.glb"));
        if (r.Code != 0) return (r.Code, r.Stdout, 0, 0, 0);
        var tris = r.Glb.Triangles().ToList();
        return (r.Code, r.Stdout, tris.Count(t => t.A.X < 5), tris.Count(t => t.A.X is >= 5 and < 15),
                tris.Count(t => t.A.X >= 15));
    }

    // [AC-glb-default-toggles-1] — fails before the fix (no-geometry)
    [Fact]
    public void Glb_ImcToggles_DefaultOn_BothPartsShown()
    {
        var r = Parts(TwoParts().Group(ToggleGroup("Toggles (Body)", 3, 1020)));
        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Stdout);
        Assert.Equal((2, 2), (r.A, r.B));
    }

    // [AC-glb-default-toggles-2] — guard
    [Fact]
    public void Glb_ImcToggles_DefaultOff_StayHidden()
    {
        var none = Parts(TwoParts().Group(ToggleGroup("Toggles (Body)", 0, 1020)));
        Assert.Equal(2, none.Code);
        Assert.Equal("{\"why\":\"no-geometry\"}\n", none.Stdout);

        var rest = Parts(TwoParts(untagged: true).Group(ToggleGroup("Toggles (Body)", 0, 1020)));
        Assert.Equal(0, rest.Code);
        Assert.Equal((0, 0, 2), (rest.A, rest.B, rest.Untagged));
    }

    // [AC-glb-default-toggles-3] — fails before the fix (no-geometry)
    [Fact]
    public void Glb_ImcToggles_OneTicked_OnlyThatPart()
    {
        var r = Parts(TwoParts().Group(ToggleGroup("Toggles (Body)", 1, 1020)));
        Assert.Equal(0, r.Code);
        Assert.Equal((2, 0), (r.A, r.B));
    }

    // [AC-glb-default-toggles-4] [EDGE-glb-default-toggles-5] — fails before the fix (nothing active: all parts)
    [Fact]
    public void Glb_OptionImcEdit_SingleDefaultClamped()
    {
        var r = Parts(TwoParts().Group(EditGroup("Single", "Look", 7, ("All", 1023), ("Hide B", 1))));
        Assert.Equal(0, r.Code);
        Assert.Equal((2, 0), (r.A, r.B));
    }

    // [AC-glb-default-toggles-4] — guard
    [Fact]
    public void Glb_OptionImcEdit_MultiDefaultTicked()
    {
        var r = Parts(TwoParts().Group(EditGroup("Multi", "Look", 2, ("All", 1023), ("Hide A", 2))));
        Assert.Equal(0, r.Code);
        Assert.Equal((0, 2), (r.A, r.B));
    }

    // [EDGE-glb-default-toggles-1] — fails before the fix (both parts)
    [Fact]
    public void Glb_ImcToggles_TickedBitInDefault_Hides()
    {
        var r = Parts(TwoParts().Group(ToggleGroup("Toggles", 1, 1023, 9001, ("Hide A", 1))));
        Assert.Equal(0, r.Code);
        Assert.Equal((0, 2), (r.A, r.B));
    }

    // [EDGE-glb-default-toggles-2] — fails before the fix (no-geometry)
    [Fact]
    public void Glb_ImcToggles_BitsPastOptions_Ignored()
    {
        var r = Parts(TwoParts().Group(ToggleGroup("Toggles (Body)", 0xFF, 1020)));
        Assert.Equal(0, r.Code);
        Assert.Equal((2, 2), (r.A, r.B));
    }

    // [EDGE-glb-default-toggles-3] — guard: the later twin governs the top and reads its own default (nothing ticked)
    [Fact]
    public void Glb_ImcToggles_LaterCaseTwinGovernsTop_ReadsOwnDefaults()
    {
        var r = Parts(TwoParts(untagged: true)
            .Group(ToggleGroup("Toggles", 2, 1020, setId: 9002))
            .Group(ToggleGroup("TOGGLES", 0, 1020)));
        Assert.Equal(0, r.Code);
        Assert.Equal((0, 0, 2), (r.A, r.B, r.Untagged));
    }

    // [EDGE-glb-default-toggles-3] — guard: a Multi twin's option edit follows the Multi group's own default
    [Fact]
    public void Glb_OptionImcEdit_MultiCaseTwin_ReadsOwnDefaults()
    {
        var r = Parts(TwoParts()
            .Group(ToggleGroup("LOOK", 0, 1023, 9002, ("Hide", 1)))
            .Group(EditGroup("Multi", "Look", 1, ("Hide", 2))));
        Assert.Equal(0, r.Code);
        Assert.Equal((0, 2), (r.A, r.B));
    }

    // [EDGE-glb-default-toggles-4] — guard
    [Fact]
    public void Glb_ImcToggles_OtherItemGroup_Ignored()
    {
        var r = Parts(TwoParts().Group(ToggleGroup("Toggles", 0, 0, setId: 9002)));
        Assert.Equal(0, r.Code);
        Assert.Equal((2, 2), (r.A, r.B));
    }

    // [EDGE-glb-default-toggles-7] — fails before the fix (no-geometry)
    [Fact]
    public void Glb_ImcGroupWinsOverDefaultOptionEdit()
    {
        var r = Parts(TwoParts()
            .Group(ToggleGroup("Toggles (Body)", 3, 1020))
            .Group(EditGroup("Multi", "Look", 1, ("Hide B", 1))));
        Assert.Equal(0, r.Code);
        Assert.Equal((2, 2), (r.A, r.B));
    }

    // [EDGE-glb-default-toggles-2] [EDGE-glb-default-toggles-3] [EDGE-glb-default-toggles-5]
    // [EDGE-glb-default-toggles-6] [EDGE-glb-default-toggles-9] [EDGE-glb-default-toggles-10]
    [Fact]
    public void GlbDefaultFiles_Selection_ReadsDefaultSettings()
    {
        string G(string type, string name, ulong ds, params string[] options)
            => "{\"Type\":\"" + type + "\",\"Name\":" + GlbPackBuilder.Q(name) + ",\"DefaultSettings\":" + ds + ",\"Options\":["
             + string.Join(",", options.Select(o => "{\"Name\":" + GlbPackBuilder.Q(o) + ",\"Files\":{\"p/" + name + ".tex\":"
                                                      + GlbPackBuilder.Q(name + "-" + o) + "}}")) + "]}";
        var b = new GlbPackBuilder()
            .Group(G("Single", "S", 9, "x", "y"))
            .Group(G("Multi", "M", 5, "m0", "m1", "m2"))
            .Group(G("Multi", "M0", 0, "n0", "n1"))
            .Group(ToggleGroup("I", 0xFF, 1020))
            .Group(ToggleGroup("I0", 0, 1020))
            .Group("{\"Type\":\"Single\",\"Name\":\"E\",\"DefaultSettings\":0,\"Options\":[]}")
            .Group("{\"Type\":\"Imc\",\"Name\":\"EI\",\"DefaultSettings\":1,\"Identifier\":{\"ObjectType\":\"Equipment\","
                 + "\"PrimaryId\":9001,\"Variant\":1,\"EquipSlot\":\"Body\"},\"DefaultEntry\":{\"MaterialId\":1,\"AttributeMask\":0},"
                 + "\"Options\":[]}")
            .Group("{\"Type\":\"Combining\",\"Name\":\"C\",\"DefaultSettings\":1,\"Options\":[{\"Name\":\"c\"}],"
                 + "\"Containers\":[{},{}]}")
            .Group(ToggleGroup("Twin", 3, 1020))
            .Group(G("Multi", "TWIN", 1, "t0"));
        var defaults = GlbDefaultFiles.Resolve(PenumbraPackage.Read(Pack(b)));
        var sel = defaults.Selection;

        Assert.Equal(["y"], sel["S"]);
        Assert.Equal(["m0", "m2"], sel["M"]);
        Assert.Empty(sel["M0"]);
        Assert.Equal(["Corset", "Shirt"], sel["I"]);
        Assert.Empty(sel["I0"]);
        foreach (var absent in new[] { "E", "EI", "C", "Twin", "TWIN" }) Assert.False(sel.ContainsKey(absent), absent);
        Assert.Equal(5, sel.Count);
        Assert.Equal("S-y", defaults.EntryOf("p/S.tex"));
    }

    // [EDGE-glb-default-toggles-8] — guard
    [Fact]
    public void Glb_DefaultDataImc_WhenNoOptionActive()
    {
        var b = TwoParts().Group(EditGroup("Multi", "Look", 0, ("All", 1023)));
        b.DefaultManipulations = ImcEdit(1);
        var r = Parts(b);
        Assert.Equal(0, r.Code);
        Assert.Equal((2, 0), (r.A, r.B));
    }
}
