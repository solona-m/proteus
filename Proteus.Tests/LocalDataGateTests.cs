using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Tests that read the owner's local data skip, naming what is missing, wherever it is not there (CI among them). Read
/// off the declared needs themselves rather than the Skip text: <see cref="LocalData.Missing"/> folds every need under
/// one unset variable into a single message, so two different need lists can skip with the same words.
/// </summary>
public class LocalDataGateTests
{
    private static string[] DeclaredNeeds(Type type, string method)
    {
        var m = type.GetMethod(method, BindingFlags.Public | BindingFlags.Instance)!;
        Assert.NotNull(m);
        var gate = Assert.Single(m.CustomAttributes, a => a.AttributeType == typeof(LocalDataFactAttribute));
        var args = (IReadOnlyCollection<CustomAttributeTypedArgument>)gate.ConstructorArguments[0].Value!;
        return args.Select(a => (string)a.Value!).ToArray();
    }

    // [AC-ci-runner-fixes-4] [AC-ci-runner-fixes-5] [EDGE-ci-runner-fixes-6] [EDGE-ci-runner-fixes-9] Exactly the real needs:
    // the tests run wherever those are present (the owner's machine) and skip wherever any is missing (CI, the LFS maps
    // included).
    [Fact]
    public void Fixed_gates_declare_their_needs()
    {
        Assert.Equal(new HashSet<string> { LocalData.Mods },
                     DeclaredNeeds(typeof(BulgeSpikeLocalTests), nameof(BulgeSpikeLocalTests.Genital_inventory)).ToHashSet());
        Assert.Equal(KeepSkinRuns.Needs.ToHashSet(),
                     DeclaredNeeds(typeof(SizeSetKeepSkinLocalTests),
                                   nameof(SizeSetKeepSkinLocalTests.Every_size_logs_the_fold_count_it_reports)).ToHashSet());
        Assert.Equal(new HashSet<string> { LocalData.GameData },
                     DeclaredNeeds(typeof(MatcapRowWriterTests),
                                   nameof(MatcapRowWriterTests.Three_lod_model_copies_and_moves_exactly_the_row_triangles)).ToHashSet());
    }

    // [AC-ci-runner-fixes-4] [EDGE-ci-runner-fixes-7]
    [Fact]
    public void No_local_data_attribute_without_needs()
    {
        var empty = new List<string>();
        foreach (var type in typeof(LocalDataGateTests).Assembly.GetTypes())
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                                              | BindingFlags.Static | BindingFlags.DeclaredOnly))
                foreach (var a in m.CustomAttributes)
                {
                    if (a.AttributeType != typeof(LocalDataFactAttribute) && a.AttributeType != typeof(LocalDataTheoryAttribute))
                        continue;
                    var needs = (IReadOnlyCollection<CustomAttributeTypedArgument>)a.ConstructorArguments[0].Value!;
                    if (needs.Count == 0) empty.Add($"{type.Name}.{m.Name}");
                }
        Assert.True(empty.Count == 0, "a local-data test that names no needs never skips: " + string.Join(", ", empty));
    }
}
