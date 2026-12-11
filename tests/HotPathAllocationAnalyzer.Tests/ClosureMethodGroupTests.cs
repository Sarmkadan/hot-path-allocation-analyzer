using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class ClosureMethodGroupTests
{
    private const string ExtensionSource = """
        using System;
        using System.Collections.Generic;
        using HotPathAllocation;

        public static class Ext
        {
            public static int Count_(this List<int> list) => list.Count;
        }

        public class Subject
        {
            private readonly List<int> _items = new();

            [HotPath]
            public Func<int> Make() => _items.Count_;
        }
        """;

    [Fact]
    public async Task ExtensionMethodGroupOnReceiver_ReportsHpa001()
    {
        var diagnostics = await AnalyzeAsync(ExtensionSource);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("extension method group", message, StringComparison.Ordinal);
        Assert.Contains("allocates a new delegate", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtensionMethodGroupOnReceiver_NoStaticLambdaFix()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(ExtensionSource));

        Assert.False(diagnostic.Properties.ContainsKey(Descriptors.FixKey));
    }

    [Fact]
    public async Task ExtensionMethodAsStaticGroup_IsCleanOnCSharp11()
    {
        var ids = await IdsAsync("""
            using System;
            using System.Collections.Generic;
            using HotPathAllocation;

            public static class Ext
            {
                public static int Count_(this List<int> list) => list.Count;
            }

            public class Subject
            {
                [HotPath]
                public Func<List<int>, int> Make() => Ext.Count_;
            }
            """);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task PlainStaticMethodGroup_StillCleanOnCSharp11()
    {
        var ids = await IdsAsync("""
            using System;
            using HotPathAllocation;

            public class Subject
            {
                private static float Clip(float x, float limit) => Math.Min(x, limit);

                [HotPath]
                public Func<float, float, float> Make() => Clip;
            }
            """);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task ExtensionMethodGroup_OnCSharp10_Reported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(ExtensionSource, languageVersion: LanguageVersion.CSharp10));

        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Contains("extension method group", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
