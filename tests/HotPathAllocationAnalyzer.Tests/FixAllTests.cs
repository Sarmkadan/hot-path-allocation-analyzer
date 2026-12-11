using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class FixAllTests
{
    [Fact]
    public async Task StaticLambda_FixAll_FixesAllMethodGroups()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public class C
            {
                private static float Add(float x, float y) => x + y;
                private static float Sub(float x, float y) => x - y;
                private static float Mul(float x, float y) => x * y;

                [HotPath]
                public void Run()
                {
                    Consume(Add);
                    Consume(Sub);
                    Consume(Mul);
                }

                private static void Consume(Func<float, float, float> f) { }
            }
            """;

        var result = await ApplyFixAllAsync(StaticLambda, source, "HPA001", version: LanguageVersion.CSharp10);

        Assert.NotNull(result);
        Assert.Equal(3, Regex.Count(result, @"static \("));
        Assert.Contains("static (arg1, arg2) => Add(arg1, arg2)", result, StringComparison.Ordinal);
        Assert.Contains("static (arg1, arg2) => Sub(arg1, arg2)", result, StringComparison.Ordinal);
        Assert.Contains("static (arg1, arg2) => Mul(arg1, arg2)", result, StringComparison.Ordinal);
        Assert.DoesNotContain("HPA001", await IdsAsync(result, languageVersion: LanguageVersion.CSharp10));
    }

    [Fact]
    public async Task StaticLambda_FixAll_AcrossTwoMethods()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public class C
            {
                private static float Add(float x, float y) => x + y;
                private static float Mul(float x, float y) => x * y;

                [HotPath]
                public void First() => Consume(Add);

                [HotPath]
                public void Second() => Consume(Mul);

                private static void Consume(Func<float, float, float> f) { }
            }
            """;

        var result = await ApplyFixAllAsync(StaticLambda, source, "HPA001", version: LanguageVersion.CSharp10);

        Assert.NotNull(result);
        Assert.Equal(2, Regex.Count(result, @"static \("));
        Assert.Contains("static (arg1, arg2) => Add(arg1, arg2)", result, StringComparison.Ordinal);
        Assert.Contains("static (arg1, arg2) => Mul(arg1, arg2)", result, StringComparison.Ordinal);
        Assert.DoesNotContain("HPA001", await IdsAsync(result, languageVersion: LanguageVersion.CSharp10));
    }

    [Fact]
    public async Task SpanOverload_FixAll_FixesIndependentCalls()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Maths
            {
                public static float Max(params float[] values) => values.Length;
                public static float Max(ReadOnlySpan<float> values) => values.Length;

                [HotPath]
                public static float Run(float a) => Max(1f, 2f, 3f) + Max(a, 5f, 6f);
            }
            """;

        var result = await ApplyFixAllAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("Max([1f, 2f, 3f])", result, StringComparison.Ordinal);
        Assert.Contains("Max([a, 5f, 6f])", result, StringComparison.Ordinal);
        Assert.DoesNotContain("HPA003", await IdsAsync(result));
    }

    // Single-pass limitation: the outer and inner edits overlap, so the batch merge keeps the outer edit and drops the inner one.
    // One FixAll pass turns Max(Max(1f, 2f, 3f), 4f) into Max([Max(1f, 2f, 3f), 4f]) and HPA003 remains on the inner call;
    // a second FixAll pass removes it.
    [Fact]
    public async Task SpanOverload_FixAll_NestedCalls_ProducesCompilableCode()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Maths
            {
                public static float Max(params float[] values) => values.Length;
                public static float Max(ReadOnlySpan<float> values) => values.Length;

                [HotPath]
                public static float Run() => Max(Max(1f, 2f, 3f), 4f);
            }
            """;

        var result = await ApplyFixAllAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.DoesNotContain("Max(Max(", result, StringComparison.Ordinal);
        var remaining = await IdsAsync(result);
        if (remaining.Contains("HPA003"))
        {
            // Single-pass limitation: a second FixAll run over the batch result must finish the job.
            var second = await ApplyFixAllAsync(SpanOverload, result, "HPA003");
            Assert.NotNull(second);
            Assert.DoesNotContain("HPA003", await IdsAsync(second));
        }
    }

    [Fact]
    public async Task SpanOverload_FixAll_PreservesNonParamsArguments()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Logger
            {
                public static void Log(string tag, params int[] values) { }
                public static void Log(string tag, ReadOnlySpan<int> values) { }

                [HotPath]
                public static void Run() => Log("tag", 1, 2);
            }
            """;

        var result = await ApplyFixAllAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("Log(\"tag\", [1, 2])", result, StringComparison.Ordinal);
        Assert.DoesNotContain("HPA003", await IdsAsync(result));
    }
}
