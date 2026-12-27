using System.Collections.Generic;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The marker experiment's resource choice only: the live temporary-collection path is exercised in game. A body
/// base/diffuse texture is preferred because it is the clearest visible surface; any loaded texture is better than failing
/// to choose one.
/// </summary>
public class ActorMarkerExperimentTests
{
    [Fact]
    public void ChoosesBodyBaseTextureOverOtherLoadedTextures()
    {
        var paths = new[]
        {
            "chara/human/c1401/obj/body/b0001/texture/c1401b0001_norm.tex",
            "chara/human/c1401/obj/body/b0001/texture/c1401b0001_base.tex",
            "chara/equipment/e6252/texture/v01_c0101e6252_top_id.tex",
            "chara/human/c1401/obj/body/b0001/model/c1401b0001_top.mdl",
        };

        Assert.Equal("chara/human/c1401/obj/body/b0001/texture/c1401b0001_base.tex",
            ActorMarkerExperiment.ChooseMarkerGamePath(paths));
    }

    [Fact]
    public void PrefersBodyDiffuseThenAnyBodyTextureThenAnyTexture()
    {
        Assert.Equal("chara/human/c0201/obj/body/b0001/texture/c0201b0001_d.tex",
            ActorMarkerExperiment.ChooseMarkerGamePath([
                "chara/equipment/e0001/texture/x.tex",
                "chara/human/c0201/obj/body/b0001/texture/c0201b0001_d.tex",
                "chara/human/c0201/obj/body/b0001/texture/c0201b0001_mask.tex",
            ]));
        Assert.Equal("chara/human/c0201/obj/body/b0001/texture/c0201b0001_mask.tex",
            ActorMarkerExperiment.ChooseMarkerGamePath([
                "chara/equipment/e0001/texture/x.tex",
                "chara/human/c0201/obj/body/b0001/texture/c0201b0001_mask.tex",
            ]));
        Assert.Equal("chara/equipment/e0001/texture/x.tex",
            ActorMarkerExperiment.ChooseMarkerGamePath(["chara/equipment/e0001/texture/x.tex", "chara/common/misc.mdl"]));
    }

    [Fact]
    public void NoTexture_ReturnsNull()
    {
        Assert.Null(ActorMarkerExperiment.ChooseMarkerGamePath([
            "chara/equipment/e0001/model/c0201e0001_top.mdl",
            "chara/equipment/e0001/material/v0001/mt_c0201e0001_top_a.mtrl",
        ]));
    }

    [Fact]
    public void BuildFreezePaths_MapsModdedResources_AndExcludesMarker()
    {
        var map = new Dictionary<string, HashSet<string>>
        {
            [@"C:\mods\A\body_base.tex"] = ["chara/human/c1401/obj/body/b0001/texture/c1401b0001_base.tex"],
            [@"C:\mods\B\coat.tex"] = ["chara/equipment/e6252/texture/top_id.tex"],
            ["chara/vanilla.tex"] = ["chara/vanilla.tex"],
            [@"C:\mods\C\alias.tex"] = ["chara/a.tex", "chara/b.tex"],
        };

        var freeze = ActorMarkerExperiment.BuildFreezePaths(map, "chara/human/c1401/obj/body/b0001/texture/c1401b0001_base.tex");

        Assert.Equal(3, freeze.Count);
        Assert.False(freeze.ContainsKey("chara/human/c1401/obj/body/b0001/texture/c1401b0001_base.tex"));
        Assert.False(freeze.ContainsKey("chara/vanilla.tex"));
        Assert.Equal(@"C:\mods\B\coat.tex", freeze["chara/equipment/e6252/texture/top_id.tex"]);
        Assert.Equal(@"C:\mods\C\alias.tex", freeze["chara/a.tex"]);
        Assert.Equal(@"C:\mods\C\alias.tex", freeze["chara/b.tex"]);
    }
}
