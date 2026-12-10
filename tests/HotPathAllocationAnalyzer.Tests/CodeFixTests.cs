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

    [Fact]
    public async Task GenericConstraint_RewritesCalleeInAnotherDocument()
    {
        var caller = """
            using HotPathAllocation;

            public class Chain
            {
                [HotPath]
                public float Tick(float x) => Filters.Run(new LowPass(), x);
            }
            """;
        var additional = new (string, string)[]
        {
            ("Filters.cs", """
                public interface IFilter { float Apply(float x); }

                public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

                public static class Filters
                {
                    public static float Run(IFilter filter, float x) => filter.Apply(x);
                }
                """),
        };

        var result = await ApplyFixAsync(GenericConstraint, caller, "HPA002", additionalSources: additional, fixedFileName: "Filters.cs");

        Assert.NotNull(result);
        Assert.Contains("public static float Run<TFilter>(TFilter filter, float x) where TFilter : IFilter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedWhenCallSitePassesNull()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Run(IFilter filter, float x) => filter?.Apply(x) ?? x;

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x) + Run(null, x);
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }

    [Fact]
    public async Task GenericConstraint_OfferedWhenOtherCallSitesPassConcreteTypes()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public sealed class Gain : IFilter { public float Apply(float x) => x * 2f; }

            public class Chain
            {
                private static float Run(IFilter filter, float x) => filter.Apply(x);

                [HotPath]
                public float Tick(float x)
                {
                    IFilter held = new Gain();
                    return Run(new LowPass(), x) + Run(new Gain(), x) + Run(held, x);
                }
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("private static float Run<TFilter>(TFilter filter, float x) where TFilter : IFilter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_KeepsExistingTypeParameterAndConstraint()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static T Run<T>(IFilter filter, T value) where T : struct => value;

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x);
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("private static T Run<T, TFilter>(TFilter filter, T value) where T : struct where TFilter : IFilter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedWhenCallSiteUsesExplicitTypeArguments()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static T Run<T>(IFilter filter, T value) where T : struct => value;

                [HotPath]
                public float Tick(float x) => Run<float>(new LowPass(), x);
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedWhenCallSiteOmitsDefaultedParameter()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Run(float x, IFilter? filter = null) => filter?.Apply(x) ?? x;

                [HotPath]
                public float Tick(float x) => Run(x, new LowPass()) + Run(x);
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }

    [Fact]
    public async Task GenericConstraint_NullableInterfaceParameterKeepsNullableTypeParameter()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Run(IFilter? filter, float x) => filter?.Apply(x) ?? x;

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x);
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("private static float Run<TFilter>(TFilter? filter, float x) where TFilter : IFilter", result, StringComparison.Ordinal);
    }
}
