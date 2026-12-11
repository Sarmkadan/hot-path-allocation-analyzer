using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class DiagnosticLocationTests
{
    private static string Wrap(string members) => $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using HotPathAllocation;

        public class Subject
        {
        {{members}}
        }
        """;

    [Fact]
    public async Task Closure_Lambda_SpansWholeLambda()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<int, int> Make(int offset) => x => x + offset;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Equal("x => x + offset", SpanText(diagnostic));
    }

    [Fact]
    public async Task Closure_MethodGroup_SpansIdentifier()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                private int Handle(int x) => x * 2;

                [HotPath]
                public int Run()
                {
                    Func<int, int> f = Handle;
                    return f(1);
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        Assert.Equal("Handle", SpanText(diagnostic));
    }

    [Fact]
    public async Task Boxing_Conversion_SpansOperand()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public object Box(int value)
                {
                    object o = value;
                    return o;
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Equal("value", SpanText(diagnostic));
    }

    [Fact]
    public async Task Boxing_ReceiverCall_SpansReceiver()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                public struct Plain
                {
                    public int V;
                }

                [HotPath]
                public int Hash(Plain s) => s.GetHashCode();
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA002", diagnostic.Id);
        Assert.Equal("s", SpanText(diagnostic));
    }

    [Fact]
    public async Task Interpolation_SpansWholeString()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public string Label(int a) => $"{a} items";
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA005", diagnostic.Id);
        Assert.Equal("$\"{a} items\"", SpanText(diagnostic));
    }

    [Fact]
    public async Task Concatenation_ChainReportedOnceOnOutermost()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public string Join(string a, string b, string c) => a + b + c;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA005", diagnostic.Id);
        Assert.Equal("a + b + c", SpanText(diagnostic));
    }

    [Fact]
    public async Task EnumeratorBoxing_SpansCollectionExpression()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public int Sum(IEnumerable<int> source)
                {
                    var total = 0;
                    foreach (var x in source)
                    {
                        total += x;
                    }

                    return total;
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA006", diagnostic.Id);
        Assert.Equal("source", SpanText(diagnostic));
    }

    [Fact]
    public async Task Async_Method_SpansIdentifier()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public async Task Run()
                {
                    await Task.CompletedTask;
                }
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        Assert.Equal("Run", SpanText(diagnostic));
    }

    [Fact]
    public async Task Async_Lambda_SpansAsyncKeyword()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<Task> Make() => async () => await Task.CompletedTask;
            """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA007", diagnostic.Id);
        Assert.Equal("async", SpanText(diagnostic));
    }

    [Fact]
    public async Task Diagnostics_AreSortedAndLocatedInTestFile()
    {
        var diagnostics = await AnalyzeAsync(Wrap("""
                [HotPath]
                public Func<int, int> Closure(int offset) => x => x + offset;

                [HotPath]
                public object Box(int value)
                {
                    object o = value;
                    return o;
                }

                [HotPath]
                public string Label(int a) => $"{a} items";

                [HotPath]
                public int Sum(IEnumerable<int> source)
                {
                    var total = 0;
                    foreach (var x in source)
                    {
                        total += x;
                    }

                    return total;
                }

                [HotPath]
                public async Task Run()
                {
                    await Task.CompletedTask;
                }
            """));

        var ids = diagnostics.Select(d => d.Id).Distinct().ToArray();
        Assert.Contains("HPA001", ids);
        Assert.Contains("HPA002", ids);
        Assert.Contains("HPA005", ids);
        Assert.Contains("HPA006", ids);
        Assert.Contains("HPA007", ids);

        Assert.All(diagnostics, d => Assert.Equal("/src/Test.cs", d.Location.SourceTree!.FilePath));
        var starts = diagnostics.Select(d => d.Location.SourceSpan.Start).ToArray();
        Assert.Equal(starts.Order().ToArray(), starts);
    }
}
