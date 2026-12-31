using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// An automatic refit never takes the name of a size made by hand: saved over it and marked automatic, the automatic undo
/// would delete the player's own size. Over real temp mod folders.
/// </summary>
public sealed class AutomaticNameTests : IDisposable
{
    private const string Top = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
    private const string Group = "Body — top";
    private const string Name = "Rue+ — Medium";

    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-autoname-" + Guid.NewGuid().ToString("N"), "Outfit");

    public AutomaticNameTests()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Outfit", "Someone", ""));
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch { /* best effort */ }
    }

    private BodyRetargetWriter.Outcome Save(string option, string gamePath, bool auto, byte tag, string? garmentRel = null)
        => BodyRetargetWriter.Save(root, Group, gamePath, "Rue+", "Bibo+ — Medium",
                                   [new BodyRetargetWriter.Refit(option, [tag], "Medium")], auto: auto, garmentRel: garmentRel);

    private string Free(string gamePath = Top)
        => RefitCore.AutomaticName(BodyRetargetWriter.ReadRecord(root), Group, Name, gamePath);

    private byte[] Model(string option, string gamePath)
        => File.ReadAllBytes(Path.Combine(root, BodyRetargetWriter.ReadRecord(root)!.Options
                                                                  .Single(e => e.Name == option && e.GamePath == gamePath).File));

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-23")]
    public void A_name_held_by_hand_gets_a_number_and_one_of_ours_does_not()
    {
        Assert.Equal(Name, Free());                                     // nothing recorded at all
        Assert.True(Save(Name, Top, auto: true, 1).Ok);
        Assert.Equal(Name, Free());                                     // our own refit is saved again under its name

        Assert.True(Save("Rue+ — Large", Top, auto: false, 2).Ok);
        Assert.Equal("Rue+ — Large (2)", RefitCore.AutomaticName(BodyRetargetWriter.ReadRecord(root), Group, "Rue+ — Large", Top));
        Assert.True(Save("Rue+ — Large (2)", Top, auto: false, 3).Ok);
        Assert.Equal("Rue+ — Large (3)", RefitCore.AutomaticName(BodyRetargetWriter.ReadRecord(root), Group, "Rue+ — Large", Top));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-23")]
    public void Another_pieces_hand_made_size_does_not_take_the_name()
    {
        Assert.True(Save(Name, Legs, auto: false, 1).Ok);

        Assert.Equal(Name, Free(Top));
        Assert.Equal(Name + " (2)", Free(Legs));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-23")]
    public void The_numbered_refit_is_found_again_and_undone_alone()
    {
        Assert.True(Save(Name, Top, auto: false, 1).Ok);
        string free = Free();
        Assert.True(Save(free, Top, auto: true, 2).Ok);

        Assert.Equal(free, Free());                                     // the next refit saves over its own
        Assert.True(AutoRefitWatcher.Existing(root, Group, free, Top));
        Assert.Equal([free], AutoRefitUndo.Undo(root, Top)!.Removed);
        Assert.Equal([1], Model(Name, Top));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-6")]
    public void The_writer_itself_refuses_an_automatic_save_over_a_size_made_by_hand()
    {
        Assert.True(Save(Name, Top, auto: false, 1).Ok);

        Assert.False(Save(Name, Top, auto: true, 2).Ok);

        Assert.Equal([1], Model(Name, Top));
        Assert.False(BodyRetargetWriter.ReadRecord(root)!.Options.Single().Auto);
        Assert.True(Save(Name, Top, auto: false, 3).Ok);                // the player's own save replaces it, as always
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-6")]
    public void An_automatic_save_of_another_piece_joins_the_option_and_leaves_the_hand_made_one()
    {
        Assert.True(Save(Name, Legs, auto: false, 1).Ok);

        Assert.True(Save(Name, Top, auto: true, 2).Ok);

        Assert.Equal([1], Model(Name, Legs));
        Assert.Equal([2], Model(Name, Top));
        var record = BodyRetargetWriter.ReadRecord(root)!;
        Assert.False(record.Options.Single(e => e.GamePath == Legs).Auto);
        Assert.True(record.Options.Single(e => e.GamePath == Top).Auto);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-11")]
    public void A_size_made_by_hand_records_the_file_it_was_cut_from_and_nothing_else_of_its_source()
    {
        Assert.True(Save(Name, Top, auto: false, 1, garmentRel: @"size\m\top.mdl").Ok);

        var e = BodyRetargetWriter.ReadRecord(root)!.Options.Single();
        Assert.Equal("size/m/top.mdl", e.GarmentRel);
        Assert.Null(e.Targets);                                         // what tells it from an automatic refit's entry
        Assert.Null(e.SourceDir);
        Assert.Null(e.SourceRel);

        Assert.True(Save(Name, Top, auto: false, 1, garmentRel: "../outside.mdl").Ok);
        Assert.Null(BodyRetargetWriter.ReadRecord(root)!.Options.Single().GarmentRel);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-23")]
    public void Both_shared_steps_use_the_name()
    {
        string src = File.ReadAllText(Path.Combine(Here(), "..", "Proteus", "Services", "AutoRefit", "AutoRefitWatcher.cs"));
        int putBack = src.IndexOf("private async Task<bool> LetBeOrPutBack(", StringComparison.Ordinal);
        int save = src.IndexOf("private async Task<(string Root, string Option, string? Warning)?> SaveAndWear(", StringComparison.Ordinal);
        Assert.True(putBack > 0 && save > putBack);
        Assert.Contains("RefitCore.AutomaticName(", src[putBack..save]);
        Assert.Contains("RefitCore.AutomaticName(", src[save..src.IndexOf("BodyRetargetWriter.Save(", save, StringComparison.Ordinal)]);
    }

    private static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
}
