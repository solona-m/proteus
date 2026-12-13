using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Proteus.Services;

/// <summary>
/// The legs a chest piece's hem was made on: read from the hem (<see cref="BodySizeMatch.Rank"/> with <c>hem</c>), or
/// pinned by the CLI's --legs-from (<see cref="Request.LegsFrom"/>).
/// </summary>
internal static partial class SizeSetRefit
{
    /// <summary>
    /// The legs a chest piece's hem was made on, from its reading and the pin: the pin when one is given (it wins, and the
    /// note names the reading when that differs), else the reading when it proceeds, else none — the hips are then left as
    /// they are.
    /// </summary>
    /// <param name="given">The pinned legs (<see cref="LegsPin.Resolve"/>); null when there is no pin for this piece.</param>
    /// <param name="whyNot">Why a pin given on the command line does not apply here; null when it does or there is none.</param>
    /// <param name="name">The source garment, for the notes.</param>
    internal static BodyOption? HemLegs(BodySizeMatch.Ranking ranking, BodyOption? given, string? whyNot, string name,
                                        Action<string> note)
    {
        var read = AutoRefitDecisions.Proceed(ranking.Confidence) ? ranking.Best?.Option : null;
        if (given != null)
        {
            string reading = read == null ? $"; the reading: {ranking.Confidence}"
                           : RefitCore.Normal(read.Rel) == RefitCore.Normal(given.Rel) ? " (the reading agrees)"
                           : $"; the reading: {read.Label} ({ranking.Confidence})";
            note($"{name}: the hem's legs taken as given: {given.Label}{reading}");
            return given;
        }
        if (whyNot != null) note($"{name}: {whyNot}; the reading stands");
        if (read != null) return read;
        note($"{name}: the hem's legs not read ({ranking.Confidence}), hips left as they are");
        return null;
    }

    /// <summary>
    /// The CLI's --legs-from for one run: the legs file a chest piece's hem was made on, taken for every chest piece made
    /// on the body mod it first names a legs file of. A piece made on another body mod that also has the file reads its
    /// own legs — the pin is the author's word about one body — and the run's report says so; it also says when the pin
    /// was applied to more than one source garment, which an author's S/M/L tops made on different legs sizes would be.
    /// </summary>
    internal sealed class LegsPin(string? rel)
    {
        private string? boundDir, boundName;
        private readonly Dictionary<string, string> garments = new(StringComparer.Ordinal);
        private readonly List<string> otherBodies = [];

        /// <summary>The pinned legs for a chest piece made on <paramref name="bodyDir"/>, or why the pin does not apply.</summary>
        /// <param name="garment">The source garment's name, for the report.</param>
        /// <param name="garmentBytes">Its bytes: two names of one file are one garment.</param>
        internal (BodyOption? Given, string? WhyNot) Resolve(string bodyDir, string bodyName,
                                                             IReadOnlyList<BodyOption> legsOptions, string garment,
                                                             byte[] garmentBytes)
        {
            if (rel == null) return (null, null);
            if (OptionByFile(legsOptions, rel) is not { } option)
                return (null, $"--legs-from \"{rel}\" is no legs file of {bodyName}");

            if (boundDir == null)
            {
                boundDir = bodyDir;
                boundName = bodyName;
            }
            else if (!string.Equals(boundDir, bodyDir, StringComparison.OrdinalIgnoreCase))
            {
                if (!otherBodies.Contains(bodyName, StringComparer.Ordinal)) otherBodies.Add(bodyName);
                return (null, $"--legs-from \"{rel}\" is bound to {boundName}, the first body it named a legs file of");
            }

            garments.TryAdd(Convert.ToHexString(SHA256.HashData(garmentBytes)), garment);
            return (option, null);
        }

        /// <summary>What the run's report warns of, once every piece is done.</summary>
        internal IEnumerable<string> Warnings()
        {
            if (garments.Count > 1)
                yield return $"--legs-from \"{rel}\" pinned the hem's legs of {garments.Count} source garments: "
                             + string.Join(", ", garments.Values);
            foreach (string body in otherBodies)
                yield return $"--legs-from \"{rel}\" also names a legs file of {body}; its pieces read their own legs";
        }
    }
}
