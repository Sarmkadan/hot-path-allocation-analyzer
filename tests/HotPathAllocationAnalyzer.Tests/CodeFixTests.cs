using Microsoft.CodeAnalysis.CSharp;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class CodeFixTests
{
    [Fact]
    public async Task StaticLambda_ReplacesStaticMethodGroup()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public class C
            {
                private static float Clip(float x, float limit) => Math.Min(x, limit);

                [HotPath]
                public Func<float, float, float> Make() => Clip;
            }
            """;

        var result = await ApplyFixAsync(StaticLambda, source, "HPA001", LanguageVersion.CSharp10);

        Assert.NotNull(result);
        Assert.Contains("=> static (arg1, arg2) => Clip(arg1, arg2);", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaticLambda_NotOfferedForCapturingLambda()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public class C
            {
                [HotPath]
                public Func<int> Make(int v) => () => v;
            }
            """;

        Assert.Null(await ApplyFixAsync(StaticLambda, source, "HPA001"));
    }

    [Fact]
    public async Task SpanOverload_FoldsParamsIntoCollectionExpression()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Mix(float gain, params float[] inputs) => gain * inputs.Length;
                public static float Mix(float gain, ReadOnlySpan<float> inputs) => gain * inputs.Length;

                [HotPath]
                public static float Run(float a, float b) => Mix(0.5f, a, b);
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("Mix(0.5f, [a, b])", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_NotOfferedWithoutSpanOverload()
    {
        var source = """
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Mix(params float[] inputs) => inputs.Length;

                [HotPath]
                public static float Run(float a) => Mix(a, a);
            }
            """;

        Assert.Null(await ApplyFixAsync(SpanOverload, source, "HPA003"));
    }

    [Fact]
    public async Task GenericConstraint_RewritesCalleeSignature()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Run(IFilter filter, float x)
                {
                    return filter.Apply(x);
                }

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x);
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("private static float Run<TFilter>(TFilter filter, float x) where TFilter : IFilter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedForObjectParameter()
    {
        var source = """
            using HotPathAllocation;

            public class C
            {
                private static int Use(object o) => o.GetHashCode();

                [HotPath]
                public int Tick(int x) => Use(x);
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }
}
