using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Where gear bindings are wired in, pinned by reading the source: <c>GearBindingService</c>'s Dalamud side cannot be built
/// in a test. The decisions themselves are unit-tested (planner, engine, tick). Textual and deliberately so: change these
/// with the code.
/// </summary>
public class GearBindingWiringTests
{
    private static string RepoDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepoDir(), "Proteus", relative));

    /// <summary>The body of the first block whose header contains <paramref name="signature"/>, braces matched.</summary>
    internal static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    /// <summary>Every call to <paramref name="callee"/> in <paramref name="body"/>, its arguments included.</summary>
    internal static string[] Calls(string body, string callee)
        => Regex.Matches(body, @"(?<![\w])" + Regex.Escape(callee) + @"\((?>[^()]+|\((?<d>)|\)(?<-d>))*(?(d)(?!))\)")
                .Select(m => m.Value).ToArray();

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Design_restore_still_uses_PriorityWriteCheck()
    {
        var design = Source("Services/DesignBindingService.cs");
        Assert.Single(Calls(Method(design, "private bool PriorityAccepted("), "PriorityWriteCheck.Accepted"));
        Assert.Single(Calls(Method(design, "private List<string> VerifyPriorityWrites("), "PriorityWriteCheck.Verify"));
        Assert.DoesNotContain("record struct PriorityWrite", design);
        // The log text design restores print is unchanged.
        Assert.Contains("priorities set: {0}", design);
        Assert.Contains("old value — the collection in use may be a temporary one", design);
    }
}
