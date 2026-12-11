using System.Globalization;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class SpanOverloadCandidateTests
{
    [Fact]
    public async Task PrivateSpanOverload_DoesNotOfferFix()
    {
        var diagnostics = await AnalyzeAsync("""
            using System;
            using HotPathAllocation;

            public static class Sums
            {
                private static int Sum(ReadOnlySpan<int> v) => v.Length;
                public static int Sum(params int[] v) => v.Length;
            }

            public class Caller
            {
                [HotPath]
                public int Run() => Sums.Sum(1, 2, 3);
            }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.False(diagnostic.Properties.ContainsKey("HpaFix"));
        Assert.Contains("pass a cached array", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublicSpanOverload_OffersFix()
    {
        var diagnostics = await AnalyzeAsync("""
            using System;
            using HotPathAllocation;

            public static class Sums
            {
                public static int Sum(ReadOnlySpan<int> v) => v.Length;
                public static int Sum(params int[] v) => v.Length;
            }

            public class Caller
            {
                [HotPath]
                public int Run() => Sums.Sum(1, 2, 3);
            }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.Equal("span-overload", diagnostic.Properties["HpaFix"]);
    }

    [Fact]
    public async Task InternalOverloadFromSameAssembly_OffersFix()
    {
        var diagnostics = await AnalyzeAsync("""
            using System;
            using HotPathAllocation;

            public static class Sums
            {
                internal static int Sum(ReadOnlySpan<int> v) => v.Length;
                public static int Sum(params int[] v) => v.Length;
            }

            public class Caller
            {
                [HotPath]
                public int Run() => Sums.Sum(1, 2, 3);
            }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.Equal("span-overload", diagnostic.Properties["HpaFix"]);
    }

    [Fact]
    public async Task GenericCandidateWithUnrelatedTypeParameter_DoesNotOfferFix()
    {
        var diagnostics = await AnalyzeAsync("""
            using System;
            using HotPathAllocation;

            public static class Logs
            {
                public static void Log(string s, params int[] v) { }
                public static void Log<T>(T x, ReadOnlySpan<T> v) { }

                [HotPath]
                public static void Run() => Log("a", 1, 2);
            }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.False(diagnostic.Properties.ContainsKey("HpaFix"));
    }

    [Fact]
    public async Task RefParameterMismatch_DoesNotOfferFix()
    {
        var diagnostics = await AnalyzeAsync("""
            using System;
            using HotPathAllocation;

            public static class Refs
            {
                public static int Sum(ref int seed, params int[] v) => seed + v.Length;
                public static int Sum(int seed, ReadOnlySpan<int> v) => seed + v.Length;

                [HotPath]
                public static int Run(int seed) => Sum(ref seed, 1, 2);
            }
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "HPA003");
        Assert.False(diagnostic.Properties.ContainsKey("HpaFix"));
    }
}
