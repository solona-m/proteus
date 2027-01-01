using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Which options of one body mod, in one slot and race, are the same build: the same body drawn with underwear or nude,
/// not another size. Told by the skin alone, never by a name: nearly all of the smaller skin's points lie on the larger's.
/// A women's nude legs carry crotch skin a men's body has no place for, so the underwear ones of the same build can match
/// a men's body where the nude ones do not, and the other way about.
/// </summary>
internal static class SameBuild
{
    /// <summary>
    /// The share of the smaller skin's points that must lie on the larger's (<see cref="GameModelCopy.Tolerance"/>).
    /// Measured: Bibo+'s SFW Undies and its nude legs of one size share 92%, the next nearest pair 78%; Fabulous Trans
    /// Men's SFW legs and their own nude ones 100%.
    /// </summary>
    internal const double MinShare = 0.85;

    /// <summary>A body option's skin: its welded points, every one (x, y, z each) and how many triangles it draws.</summary>
    internal sealed record Skin(float[] Points, int Triangles);

    /// <summary>The skin of a body model; null when it has none.</summary>
    internal static Skin? SkinOf(ModelParts body)
    {
        var points = BodySizeMatch.AllSkinPoints(body);
        if (points.Count == 0) return null;
        var flat = new float[points.Count * 3];
        for (int i = 0; i < points.Count; i++)
            (flat[3 * i], flat[3 * i + 1], flat[3 * i + 2]) = (points[i].X, points[i].Y, points[i].Z);
        return new Skin(flat, body.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                        .Sum(p => p.Triangles.Length / 3));
    }

    /// <summary>A catalog's skins, each file read once; null for one that can't be read, said through
    /// <paramref name="note"/>.</summary>
    internal static Func<BodyOption, Skin?> Reader(BodySizeCatalog catalog, Action<string> note)
    {
        var read = new Dictionary<string, Skin?>(StringComparer.OrdinalIgnoreCase);
        return option =>
        {
            string path = catalog.PathOf(option);
            if (read.TryGetValue(path, out var known)) return known;
            Skin? skin = null;
            try
            {
                if (File.Exists(path) && ModelPartReader.Read(File.ReadAllBytes(path)) is { } body) skin = SkinOf(body);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                note($"{Path.GetFileName(path)} could not be read ({e.GetType().Name})");
            }
            return read[path] = skin;
        };
    }

    /// <summary>How much of the smaller of two skins lies on the larger, 0 to 1.</summary>
    internal static double Share(Skin a, Skin b)
    {
        var (matchedA, totalA, matchedB, totalB) = GameModelCopy.Match(a.Points, b.Points);
        if (totalA == 0 || totalB == 0) return 0;
        return totalA <= totalB ? (double)matchedA / totalA : (double)matchedB / totalB;
    }

    /// <summary>The other <paramref name="options"/> of <paramref name="asked"/>'s build, the best share first and the
    /// listed order among equals. None when its skin can't be read.</summary>
    internal static List<BodyOption> Of(BodyOption asked, IReadOnlyList<BodyOption> options, Func<BodyOption, Skin?> skinOf)
    {
        if (skinOf(asked) is not { } own) return [];
        return options.Where(o => !ReferenceEquals(o, asked) && RefitCore.Normal(o.Rel) != RefitCore.Normal(asked.Rel))
                      .Select(o => (Option: o, Share: skinOf(o) is { } skin ? Share(own, skin) : 0))
                      .Where(o => o.Share >= MinShare)
                      .OrderByDescending(o => o.Share)
                      .Select(o => o.Option)
                      .ToList();
    }

    /// <summary>The nude one of <paramref name="asked"/>'s build: the nearest of it that draws more skin; null for none.</summary>
    internal static BodyOption? NudeOf(BodyOption asked, IReadOnlyList<BodyOption> options, Func<BodyOption, Skin?> skinOf)
        => skinOf(asked) is { } own
            ? Of(asked, options, skinOf).FirstOrDefault(o => skinOf(o)!.Triangles > own.Triangles)
            : null;
}
