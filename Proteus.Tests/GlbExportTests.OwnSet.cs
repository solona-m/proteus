extern alias RefitCli;

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using GlbPackView = RefitCli::Proteus.Refit.Glb.GlbPackView;

namespace Proteus.Tests;

/// <summary>
/// Plan glb-own-set-material: a short gear material name resolves in the model's own set when the pack ships it there,
/// as the game reads it (a jacket moved from glove set e6116 onto the Acacia bracelet a0134 still names its glove material).
/// </summary>
public sealed partial class GlbExportTests
{
    private const string AccModel = "chara/accessory/a9134/model/c0201a9134_wrs.mdl";
    private const string GlvModel = "chara/equipment/e9116/model/c0201e9116_glv.mdl";
    private const string GlvA = "mt_c0201e9116_glv_a.mtrl", GlvB = "mt_c0201e9116_glv_b.mtrl", WrsA = "mt_c0201a9134_wrs_a.mtrl";

    private static string AccMat(int v, string leaf = GlvA) => $"chara/accessory/a9134/material/v{v:D4}/{leaf}";
    private static string GlvMat(int v, string leaf = GlvA) => $"chara/equipment/e9116/material/v{v:D4}/{leaf}";

    /// <summary>A material at <paramref name="gamePath"/> whose normal and id maps are <paramref name="side"/> px, row 0
    /// coloured; its textures are named for the path, so no two copies share one.</summary>
    private static void At(GlbPackBuilder b, string gamePath, int side, float red, string shader = "character.shpk")
    {
        string key = "chara/equipment/e9999/texture/" + gamePath.Replace('/', '_').Replace(".mtrl", "");
        b.File(gamePath, Material(shader, normal: key + "_n.tex", index: key + "_id.tex",
                                  rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(red, 0, 0)) }));
        b.File(key + "_n.tex", FlatNormal(side, side));
        b.File(key + "_id.tex", Flat(side, side, 0, 255, 0));
    }

    /// <summary>A default-on group option writing the accessory's Wrists IMC entries for <paramref name="variants"/>.</summary>
    private static string AccImcGroup(params (int Variant, int MaterialId)[] variants)
        => "{\"Type\":\"Multi\",\"Name\":\"Acacia Bracelet\",\"DefaultSettings\":1,\"Options\":[{\"Name\":\"Everything\",\"Files\":{},"
         + "\"Manipulations\":[" + string.Join(",", variants.Select(v =>
               "{\"Type\":\"Imc\",\"Manipulation\":{\"Entry\":{\"MaterialId\":" + v.MaterialId
             + ",\"DecalId\":0,\"VfxId\":0,\"MaterialAnimationId\":0,\"AttributeMask\":1023,\"SoundId\":0},"
             + "\"ObjectType\":\"Accessory\",\"PrimaryId\":9134,\"SecondaryId\":0,\"Variant\":" + v.Variant
             + ",\"EquipSlot\":\"Wrists\",\"BodySlot\":\"Unknown\"}}")) + "]}]}";

    /// <summary>Each primitive's base red, left to right by its lowest x.</summary>
    private static List<int> RedsByX(GlbFile glb)
        => glb.Primitives.Select(p => (X: glb.Positions(p).Min(v => v.X), Red: BaseRed(glb, p.GetProperty("material").GetInt32())))
                         .OrderBy(x => x.X).Select(x => x.Red).ToList();

    /// <summary>Where the export resolves <paramref name="name"/> for the model at <paramref name="modelPath"/>, after its
    /// folder choice, as the scene writer asks.</summary>
    private static string? Resolved(string pack, string modelPath, string name)
    {
        using var view = GlbPackView.Open(pack, null, GlbLimits.Default);
        var edits = ContentImcEdits.From(view.Contents);
        var model = view.Models.First(m => m.GamePath == modelPath);
        var names = SecondSkinWriter.MaterialNames(view.ReadGameFile(model.GamePath, keep: false)!)
                                    .Distinct(System.StringComparer.Ordinal).ToList();
        view.ChooseVariant(model, names, edits);
        return view.MaterialPath(model, name, edits);
    }

    // [AC-glb-own-set-material-1] [EDGE-glb-own-set-material-4]
    [Fact]
    public void Glb_OwnSet_RealShape_AccessoryGetsGloveMaterial()
    {
        // As the Cyberfluff bracelet pack: one characterlegacy entry redirected from six a-set folders, the IMC in a
        // default-on option, and a second glove material the pack ships nowhere.
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + GlvA, 0), Quad("/" + GlvB, 10)));
        const string Tex = "chara/equipment/e9116/texture/v01_c0201e9116_glv";
        var mtrl = Material("characterlegacy.shpk", normal: Tex + "_n.tex", index: Tex + "_id.tex",
                            rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 0, 0)) });
        for (int v = 1; v <= 6; v++) b.File(AccMat(v), mtrl, "acacia bracelet/glv_a.mtrl");
        b.File(Tex + "_n.tex", FlatNormal(16, 16));
        b.File(Tex + "_id.tex", Flat(16, 16, 0, 255, 0));
        b.Group(AccImcGroup(Enumerable.Range(0, 7).Select(v => (v, v)).ToArray()));
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.True(r.Glb.ImageCount > 0);
        var byX = r.Glb.Primitives.OrderBy(p => r.Glb.Positions(p).Min(v => v.X))
                                  .Select(p => r.Glb.Materials[p.GetProperty("material").GetInt32()]).ToList();
        Assert.True(byX[0].GetProperty("pbrMetallicRoughness").TryGetProperty("baseColorTexture", out _));
        Near(255, (byte)BaseRed(r.Glb, r.Glb.Primitives.OrderBy(p => r.Glb.Positions(p).Min(v => v.X)).First()
                                                     .GetProperty("material").GetInt32()));
        Assert.False(byX[1].GetProperty("pbrMetallicRoughness").TryGetProperty("baseColorTexture", out _));   // glv_b: flat, as today
        Assert.StartsWith("chara/accessory/a9134/material/", Resolved(pack, AccModel, "/" + GlvA));
    }

    // [AC-glb-own-set-material-2]
    [Theory]
    [InlineData(new[] { 1, 16, 5, 64 }, 0, 5)]            // the richest, not the lowest
    [InlineData(new[] { 1, 16, 5, 64 }, 1, 5)]            // the IMC folder, a placeholder, gives way
    [InlineData(new[] { 1, 16, 3, 32, 5, 64 }, 3, 3)]     // the IMC folder kept: neither richest nor lowest
    [InlineData(new[] { 1, 16, 3, 16 }, 0, 1)]            // a tie, no IMC: the lowest
    public void Glb_OwnSet_ColourwayChosenInModelSet(int[] folders, int imc, int expected)
    {
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + GlvA)));
        for (int i = 0; i < folders.Length; i += 2) At(b, AccMat(folders[i]), folders[i + 1], folders[i] / 10f);
        if (imc > 0) b.Group(AccImcGroup((1, imc)));
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Near(GlbMaterialSrgb(expected / 10f), (byte)BaseRed(r.Glb));
        Assert.Equal(AccMat(expected), Resolved(pack, AccModel, "/" + GlvA));
    }

    // [EDGE-glb-own-set-material-2] [EDGE-glb-own-set-material-10]
    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 2)]
    public void Glb_OwnSet_ChosenFolderLacksLeaf_ImcThenLowest(bool withImc, int expected)
    {
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + WrsA, 0), Quad("/" + GlvA, 10)));
        At(b, AccMat(1, WrsA), 16, 0.1f);
        At(b, AccMat(5, WrsA), 64, 0.5f);       // richest: chosen, and the IMC v0003 a placeholder against it
        At(b, AccMat(2), 16, 0.2f);
        At(b, AccMat(3), 16, 0.3f);
        At(b, GlvMat(5), 16, 0.9f);             // a decoy in the leaf's own set, never shown
        if (withImc) b.Group(AccImcGroup((1, 3)));
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(new[] { GlbMaterialSrgb(0.5f), GlbMaterialSrgb(expected / 10f) }, RedsByX(r.Glb));
        Assert.Equal(AccMat(5, WrsA), Resolved(pack, AccModel, "/" + WrsA));
        Assert.Equal(AccMat(expected), Resolved(pack, AccModel, "/" + GlvA));
    }

    // [EDGE-glb-own-set-material-3]
    [Fact]
    public void Glb_OwnSet_CrossSetLeafVotes()
    {
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + WrsA, 0), Quad("/" + GlvA, 10)));
        At(b, AccMat(1, WrsA), 16, 0.1f);
        At(b, AccMat(5, WrsA), 16, 0.5f);
        At(b, AccMat(5), 16, 0.7f);
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(new[] { GlbMaterialSrgb(0.5f), GlbMaterialSrgb(0.7f) }, RedsByX(r.Glb));
        Assert.Equal(AccMat(5, WrsA), Resolved(pack, AccModel, "/" + WrsA));
    }

    // [EDGE-glb-own-set-material-11]
    [Fact]
    public void Glb_OwnSet_CrossSetLeafCountBeatsPixels()
    {
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + WrsA, 0), Quad("/" + GlvA, 10)));
        At(b, AccMat(1, WrsA), 64, 0.1f);
        At(b, AccMat(5, WrsA), 16, 0.5f);
        At(b, AccMat(5), 16, 0.7f);
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(new[] { GlbMaterialSrgb(0.5f), GlbMaterialSrgb(0.7f) }, RedsByX(r.Glb));
        Assert.Equal(16, BaseImage(r.Glb, r.Glb.Primitives.OrderBy(p => r.Glb.Positions(p).Min(v => v.X)).First()
                                                          .GetProperty("material").GetInt32()).Width);
        Assert.Equal(AccMat(5, WrsA), Resolved(pack, AccModel, "/" + WrsA));
    }

    // [AC-glb-own-set-material-3] [EDGE-glb-own-set-material-5]
    [Fact]
    public void Glb_OwnSet_CrossSetOnlyUnderLeafSet_Unchanged()
    {
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + GlvA)));
        At(b, GlvMat(1), 16, 0.3f);
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.True(r.Glb.ImageCount > 0);
        Near(GlbMaterialSrgb(0.3f), (byte)BaseRed(r.Glb));
        Assert.Equal(GlvMat(1), Resolved(pack, AccModel, "/" + GlvA));
    }

    // [EDGE-glb-own-set-material-1]
    [Fact]
    public void Glb_OwnSet_BothShip_ModelSetWins()
    {
        var b = new GlbPackBuilder().File(AccModel, Model(Quad("/" + GlvA)));
        At(b, AccMat(1), 16, 0.4f);
        At(b, GlvMat(1), 16, 0.2f);
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Near(GlbMaterialSrgb(0.4f), (byte)BaseRed(r.Glb));
        Assert.Equal(AccMat(1), Resolved(pack, AccModel, "/" + GlvA));
    }

    // [EDGE-glb-own-set-material-6]
    [Fact]
    public void Glb_OwnSet_TwoModelsSameLeaf_EachOwnSet()
    {
        var b = new GlbPackBuilder().File(GlvModel, Model(Quad("/" + GlvA, 0))).File(AccModel, Model(Quad("/" + GlvA, 10)));
        At(b, GlvMat(1), 16, 0.2f);
        At(b, AccMat(1), 16, 0.6f);
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(new[] { GlbMaterialSrgb(0.2f), GlbMaterialSrgb(0.6f) }, RedsByX(r.Glb));
        Assert.Equal(GlvMat(1), Resolved(pack, GlvModel, "/" + GlvA));
        Assert.Equal(AccMat(1), Resolved(pack, AccModel, "/" + GlvA));
    }

    // [EDGE-glb-own-set-material-7] [EDGE-glb-own-set-material-8]
    [Theory]
    [InlineData(TopModel, "/mt_c0201e9002_top_c.mtrl", "chara/equipment/e9001/material/v0001/mt_c0201e9002_top_c.mtrl")]
    [InlineData(AccModel, "/MT_C0201E9116_GLV_A.mtrl", "chara/accessory/a9134/material/v0001/mt_c0201e9116_glv_a.mtrl")]
    public void Glb_OwnSet_NameResolvesInModelSet(string model, string name, string shipped)
    {
        var b = new GlbPackBuilder().File(model, Model(Quad(name)));
        At(b, shipped, 16, 0.4f);
        var pack = Pack(b);
        var r = Run(pack, Out());
        Assert.Equal(0, r.Code);
        Assert.True(r.Glb.ImageCount > 0);
        Near(GlbMaterialSrgb(0.4f), (byte)BaseRed(r.Glb));
        Assert.Equal(shipped, Resolved(pack, model, name));
    }
}
