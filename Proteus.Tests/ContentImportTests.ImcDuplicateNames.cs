using System.Collections.Generic;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

public partial class ContentImportTests
{
    /// <summary>
    /// An Imc group whose options repeat a name ("Dappled Light"'s "Boots Parts": "Hide B" twice, masks 1 and 2) used to
    /// throw while the sidecar's toggles were read, failing the import and the GLB export. Options sharing a name share
    /// one entry with their bits combined (the selection arrives as names, as ImcEntrySource reads them).
    /// </summary>
    [Fact]
    public void AttributeGroups_DuplicateOptionName_BitsCombined()
    {
        var none = new Dictionary<string, string>();
        var group = new PenumbraPackage.PackGroup("Boots Parts", "Imc", 0,
            [
                new PenumbraPackage.PackOption("Hide A", null, none, [], AttributeMask: 4),
                new PenumbraPackage.PackOption("Hide B", null, none, [], AttributeMask: 1),
                new PenumbraPackage.PackOption("Hide B", null, none, [], AttributeMask: 2),
            ],
            null, ImcSetId: 6001, ImcSlot: "Feet", DefaultAttributeMask: 0x3FF);
        var pack = new PenumbraPackage.Contents("pack.pmp", 3, "Pack", "Author", null, null, null,
                                                new Dictionary<string, long>(), none, [group]);

        var groups = ContentImportService.AttributeGroups(pack);

        var g = Assert.Single(groups!);
        Assert.Equal(2, g.Options.Count);
        Assert.Equal(4, g.Options["Hide A"]);
        Assert.Equal(3, g.Options["Hide B"]);

        // The live selection lists the name once or twice (both ticked); either way both parts hide, never cancel.
        Assert.Equal(0x3FF & ~3, g.MaskFor(["Hide B"]));
        Assert.Equal(0x3FF & ~3, g.MaskFor(["Hide B", "Hide B"]));
        Assert.Equal(0x3FF & ~7, g.MaskFor(["Hide B", "Hide A", "Hide B"]));
    }
}
