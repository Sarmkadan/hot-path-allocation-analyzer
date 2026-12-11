using System.Globalization;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class InterpolationStructureTests
{
    private static string Wrap(string members) => $$"""
        using System;
        using System.Collections.Generic;
        using System.Diagnostics;
        using System.Globalization;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;
        using HotPathAllocation;

        public class Subject
        {
        {{members}}
        }
        """;

    [Fact]
    public async Task ConstInterpolation_CSharp10_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label()
                {
                    const string A = "a";
                    const string B = $"{A}-x";
                    return B;
                }
            """), languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp10);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task VerbatimInterpolated_Reports()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label(int x) => $@"{x}\n";
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task RawStringInterpolated_Reports()
    {
        var ids = await IdsAsync(Wrap("""""
                [HotPath]
                public string Label(int x) => $"""
                    value {x}
                    """;
            """""));

        Assert.Equal(["HPA005"], ids);
    }

    // Both the inner and the outer interpolation produce a string, so both allocate and both are reported.
    // The inner one is a separate allocation because it is converted to string before the outer hole consumes it;
    // the compiler does not fold it into the outer handler, so the outer one is not a single record.
    [Fact]
    public async Task NestedInterpolation_ReportsBoth()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label(int x) => $"{$"{x}"}";
            """));

        Assert.Equal(["HPA005", "HPA005"], ids);
    }

    [Fact]
    public async Task ConcatThreeParts_ReportsOnce()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Join(string a, string b, string c) => a + b + c;
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task ConcatParenthesized_ReportsOnce()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Join(string a, string b, string c) => (a + b) + c;
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task ConcatWithLiteralOnly_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label() => "a" + "b";
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task ConcatCharAndString_Reports()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label(char c, string s) => c + s;
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task NumericAddition_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public int Sum(int x, int y) => 1 + 2 + x + y;
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task FormattableStringTarget_Reports()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public int Label(int x)
                {
                    FormattableString f = $"{x}";
                    return f.ArgumentCount;
                }
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task IFormattableTarget_Reports()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public IFormattable Label(int x) => $"{x}";
            """));

        Assert.Equal(["HPA005"], ids);
    }

    [Fact]
    public async Task UserHandlerParameter_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [InterpolatedStringHandler]
                public ref struct MyHandler
                {
                    public MyHandler(int literalLength, int formattedCount) { }
                    public void AppendLiteral(string value) { }
                    public void AppendFormatted<T>(T value) { }
                }

                public void Log(MyHandler message) { }

                [HotPath]
                public void Run(int x) => Log($"value {x}");
            """));

        Assert.Empty(ids);
    }

    [Fact]
    public async Task DebugAssertHandler_IsClean()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public void Check(int x) => Debug.Assert(x > 0, $"{x}");
            """));

        Assert.Empty(ids);
    }

    // Known false negative, pinned on purpose: string.Create(provider, ref DefaultInterpolatedStringHandler) builds a
    // new string from the handler, so it allocates, but the interpolation is consumed by a handler and is not reported.
    // Fixing it is out of scope for this test file.
    [Fact]
    public async Task StringCreateWithHandler_IsCleanFalseNegative()
    {
        var ids = await IdsAsync(Wrap("""
                [HotPath]
                public string Label(int x) => string.Create(CultureInfo.InvariantCulture, $"{x}");
            """));

        Assert.Empty(ids);
    }
}
