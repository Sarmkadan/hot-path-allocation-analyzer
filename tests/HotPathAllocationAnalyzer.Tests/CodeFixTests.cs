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
    public async Task StaticLambda_CSharp8_EmitsNonStaticLambda()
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

        var result = await ApplyFixAsync(StaticLambda, source, "HPA001", LanguageVersion.CSharp8);

        Assert.NotNull(result);
        Assert.Contains("=> (arg1, arg2) => Clip(arg1, arg2);", result, StringComparison.Ordinal);
        Assert.DoesNotContain("static (", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaticLambda_CSharp9_KeepsStaticModifier()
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

        var result = await ApplyFixAsync(StaticLambda, source, "HPA001", LanguageVersion.CSharp9);

        Assert.NotNull(result);
        Assert.Contains("static (arg1, arg2) =>", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaticLambda_KeywordParameterNames_AreEscaped()
    {
        var source = """
            using HotPathAllocation;

            public class C
            {
                public delegate int Handler(int @event, int @class);

                private static int Twice(int a, int b) => a + b;

                [HotPath]
                public Handler Make() => Twice;
            }
            """;

        var result = await ApplyFixAsync(StaticLambda, source, "HPA001", LanguageVersion.CSharp10);

        Assert.NotNull(result);
        Assert.Contains("static (@event, @class) => Twice(@event, @class)", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaticLambda_SingleParameter_NoParentheses()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public class C
            {
                private static int Twice(int a) => a + a;

                [HotPath]
                public Func<int, int> Make() => Twice;
            }
            """;

        var result = await ApplyFixAsync(StaticLambda, source, "HPA001", LanguageVersion.CSharp10);

        Assert.NotNull(result);
        Assert.Contains("static arg => Twice(arg)", result, StringComparison.Ordinal);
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
    public async Task SpanOverload_PreservesTrailingComments()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Max(params float[] values) => values.Length;
                public static float Max(ReadOnlySpan<float> values) => values.Length;

                [HotPath]
                public static float Run() => Max(
                    1f,   // left
                    2f,   // right
                    3f);
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("// left", result, StringComparison.Ordinal);
        Assert.Contains("// right", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_PreservesMultilineLayoutOfKeptArguments()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Logger
            {
                public static void Log(string tag, params int[] values) { }
                public static void Log(string tag, ReadOnlySpan<int> values) { }

                [HotPath]
                public static void Run(int a)
                {
                    Log(
                        "tag",
                        a, a);
                }
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("Log(\n            \"tag\",\n            [a, a]);", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_KeepsMultilineLambdaElement()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Pipeline
            {
                public static int Apply(params Func<int, int>[] steps) => steps.Length;
                public static int Apply(ReadOnlySpan<Func<int, int>> steps) => steps.Length;

                [HotPath]
                public static int Run() => Apply(
                    x =>
                    {
                        return x + 1;
                    },
                    x => x * 2);
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("[x =>\n        {\n            return x + 1;\n        },\n        x => x * 2]", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_SingleLineStaysSingleLine()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Max(params float[] values) => values.Length;
                public static float Max(ReadOnlySpan<float> values) => values.Length;

                [HotPath]
                public static float Run() => Max(1f, 2f, 3f);
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("public static float Run() => Max([1f, 2f, 3f]);", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_Constructor_FoldsArguments()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public sealed class Bus
            {
                public Bus(params int[] ids) { }
                public Bus(ReadOnlySpan<int> ids) { }

                [HotPath]
                public static Bus Run() => new Bus(1, 2);
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("new Bus([1, 2])", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_NamedParamsArgument_NotOffered()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Mix(float gain, params float[] inputs) => gain * inputs.Length;
                public static float Mix(float gain, ReadOnlySpan<float> inputs) => gain * inputs.Length;

                [HotPath]
                public static float Run() => Mix(gain: 1f, inputs: 2f);
            }
            """;

        Assert.Null(await ApplyFixAsync(SpanOverload, source, "HPA003"));
    }

    [Fact]
    public async Task SpanOverload_NestedParamsCall_FixesOuterAndKeepsInner()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Mix(float gain, params float[] inputs) => gain * inputs.Length;
                public static float Mix(float gain, ReadOnlySpan<float> inputs) => gain * inputs.Length;

                [HotPath]
                public static float Run(float a, float b) => Mix(0.5f, a, Mix(0.5f, b, a));
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("Mix(0.5f, [a, Mix(0.5f, b, a)])", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_SingleElement()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public static class Mixer
            {
                public static float Mix(float gain, params float[] inputs) => gain * inputs.Length;
                public static float Mix(float gain, ReadOnlySpan<float> inputs) => gain * inputs.Length;

                [HotPath]
                public static float Run(float a) => Mix(0.5f, a);
            }
            """;

        var result = await ApplyFixAsync(SpanOverload, source, "HPA003");

        Assert.NotNull(result);
        Assert.Contains("Mix(0.5f, [a])", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpanOverload_CSharp11_NotOffered()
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

        Assert.Null(await ApplyFixAsync(SpanOverload, source, "HPA003", LanguageVersion.CSharp11));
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
    public async Task GenericConstraint_NotOfferedForNullableAnnotatedParameter()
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

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedForDefaultValueParameter()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Process(IFilter? filter = null) => filter?.Apply(1f) ?? 1f;

                [HotPath]
                public float Tick(float x) => Process(new LowPass());
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));

        var diagnostics = await AnalyzeAsync(source);
        Assert.Contains(diagnostics, d => d.Id == "HPA002");
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedWhenAnotherCallPassesNull()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Run(IFilter filter, float x) => filter.Apply(x);

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x);

                public float Other(float x) => Run(null, x);
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }

    [Fact]
    public async Task GenericConstraint_NotOfferedWhenUsedAsMethodGroup()
    {
        var source = """
            using System;
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static void Process(IFilter filter) => filter.Apply(1f);

                private static readonly Action<IFilter> Sink = Process;

                [HotPath]
                public void Tick(float x) => Process(new LowPass());
            }
            """;

        Assert.Null(await ApplyFixAsync(GenericConstraint, source, "HPA002"));
    }

    [Fact]
    public async Task GenericConstraint_StillOfferedWhenAllCallsInferable()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Chain
            {
                private static float Run(IFilter filter, float x) => filter.Apply(x);

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x);

                public float Other(float x) => Run(new LowPass(), x) + Run(default(LowPass), x);
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("private static float Run<TFilter>(TFilter filter, float x) where TFilter : IFilter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_UnderscoreParameter_NamesTypeParameterCleanly()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class C
            {
                private static float Process(IFilter _filter) => _filter.Apply(1f);

                [HotPath]
                public float Tick() => Process(new LowPass());
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("Process<TFilter>(TFilter _filter)", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_DiscardLikeParameter_UsesInterfaceName()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class C
            {
                private static float Process(IFilter _) => 1f;

                [HotPath]
                public float Tick() => Process(new LowPass());
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("Process<TFilter>(TFilter _)", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_NameCollidesWithTypeInScope_GetsSuffix()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class TFilter { }

            public class C
            {
                private static float Run(IFilter filter, float x) => filter.Apply(x);

                [HotPath]
                public float Tick(float x) => Run(new LowPass(), x);
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("Run<TFilter2>(TFilter2 filter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_NestedInGenericOuter_AvoidsOuterTypeParameter()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class Outer<TFilter>
            {
                public class C
                {
                    private static float Run(IFilter filter, float x) => filter.Apply(x);

                    [HotPath]
                    public float Tick(float x) => Run(new LowPass(), x);
                }
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("Run<TFilter2>(TFilter2 filter", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenericConstraint_NonAsciiParameterName_CompilesAfterFix()
    {
        var source = """
            using HotPathAllocation;

            public interface IFilter { float Apply(float x); }

            public struct LowPass : IFilter { public float Apply(float x) => x * 0.5f; }

            public class C
            {
                private static float Run(IFilter éfilter, float v) => éfilter.Apply(v);

                [HotPath]
                public float Tick(float v) => Run(new LowPass(), v);
            }
            """;

        var result = await ApplyFixAsync(GenericConstraint, source, "HPA002");

        Assert.NotNull(result);
        Assert.Contains("Run<TÉfilter>(TÉfilter éfilter, float v) where TÉfilter : IFilter", result, StringComparison.Ordinal);
    }
}
