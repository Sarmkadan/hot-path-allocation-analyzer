using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Large generated inputs (long chains, many closures, deep nesting, huge bodies, wide call graphs). The analyzer runs
/// inside the IDE, so these check that results stay correct, that no analyzer exception is raised (AD0001 is asserted by
/// <see cref="AnalyzerVerifier"/>), and that each run finishes within a generous wall-clock ceiling.
/// </summary>
public class StressTests
{
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(30);

    private const string TransitiveConfig = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        hot_path_allocation.max_depth = 16
        """;

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeWithinCeilingAsync(string source, string? editorConfig = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var diagnostics = await AnalyzeAsync(source, editorConfig);
        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < Ceiling, $"Analysis took {stopwatch.Elapsed}, ceiling is {Ceiling}.");
        return diagnostics;
    }

    private static string Wrap(string members) => new StringBuilder()
        .AppendLine("using System;")
        .AppendLine("using HotPathAllocation;")
        .AppendLine()
        .AppendLine("public class Subject")
        .AppendLine("{")
        .Append(members)
        .AppendLine("}")
        .ToString();

    [Fact]
    public async Task LongConcatenationChain_3000Parts_ReportsOnce()
    {
        var chain = new StringBuilder("\"a\"");
        for (var i = 0; i < 3000; i++)
        {
            chain.Append(i % 2 == 0 ? " + x" : " + \"b\"");
        }

        var source = Wrap($$"""
                [HotPath]
                public string Build(string x)
                {
                    var s = {{chain}};
                    return s;
                }

            """);

        var diagnostics = await AnalyzeWithinCeilingAsync(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA005", diagnostic.Id);
    }

    [Fact]
    public async Task ManyLambdasCapturingDistinctLocals_ReportsOneClosurePerLambda()
    {
        var body = new StringBuilder();
        for (var i = 0; i < 400; i++)
        {
            body.AppendLine(CultureInfo.InvariantCulture, $"        int v{i} = {i};");
            body.AppendLine(CultureInfo.InvariantCulture, $"        Func<int> f{i} = () => v{i};");
        }

        var source = Wrap($$"""
                [HotPath]
                public void Many()
                {
            {{body}}    }

            """);

        var diagnostics = await AnalyzeWithinCeilingAsync(source);

        Assert.Equal(400, diagnostics.Count(d => d.Id == "HPA001"));
        Assert.All(diagnostics, d => Assert.Equal("HPA001", d.Id));
    }

    [Fact]
    public async Task OneLambdaCapturing500Locals_ReportsOnceWithAllNames()
    {
        var declarations = new StringBuilder();
        var sum = new StringBuilder();
        for (var i = 0; i < 500; i++)
        {
            declarations.AppendLine(CultureInfo.InvariantCulture, $"        int v{i} = {i};");
            sum.Append(i == 0 ? $"v{i}" : $" + v{i}");
        }

        var source = Wrap($$"""
                [HotPath]
                public Func<int> Sum()
                {
            {{declarations}}        return () => {{sum}};
                }

            """);

        var diagnostics = await AnalyzeWithinCeilingAsync(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA001", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'v0'", message, StringComparison.Ordinal);
        Assert.Contains("'v499'", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeeplyNestedLambdas_60Levels_Terminate()
    {
        const int levels = 60;

        // Innermost body reads the outer local; every enclosing lambda therefore captures it.
        var type = "int";
        var expression = "seed";
        for (var i = 0; i < levels; i++)
        {
            type = $"Func<{type}>";
            expression = $"() => {expression}";
        }

        var source = Wrap($$"""
                [HotPath]
                public object Nest()
                {
                    int seed = 1;
                    {{type}} f = {{expression}};
                    return f;
                }

            """);

        var diagnostics = await AnalyzeWithinCeilingAsync(source);

        Assert.True(diagnostics.Count(d => d.Id == "HPA001") >= levels, $"Expected at least {levels} HPA001, got {diagnostics.Length} diagnostics.");
        Assert.All(diagnostics, d => Assert.Equal("HPA001", d.Id));
    }

    [Fact]
    public async Task HugeMethod_20000Statements_Terminates()
    {
        var body = new StringBuilder();
        for (var i = 0; i < 20000; i++)
        {
            body.AppendLine("        x += i;");
        }

        var source = Wrap($$"""
                [HotPath]
                public int Huge(int n)
                {
                    int x = 0;
                    int i = n;
            {{body}}        object boxed = x;
                    return x;
                }

            """);

        var diagnostics = await AnalyzeWithinCeilingAsync(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("HPA002", diagnostic.Id);
    }

    [Fact]
    public async Task WideCallGraph_Transitive_300Methods_ReportsNothing()
    {
        const int helpers = 300;

        // Each helper calls the next two, so the number of call paths grows like Fibonacci until the depth budget stops it.
        // Nothing allocates, so the transitive walk must find nothing; an exponential re-walk would only show up as a timeout.
        var members = new StringBuilder();
        var hotBody = new StringBuilder("x");
        for (var i = 0; i < helpers; i++)
        {
            hotBody.Append(CultureInfo.InvariantCulture, $" + H{i}(x)");
            var callees = new StringBuilder("x");
            if (i + 1 < helpers)
            {
                callees.Append(CultureInfo.InvariantCulture, $" + H{i + 1}(x)");
            }

            if (i + 2 < helpers)
            {
                callees.Append(CultureInfo.InvariantCulture, $" + H{i + 2}(x)");
            }

            members.AppendLine(CultureInfo.InvariantCulture, $"    static int H{i}(int x) => {callees};");
        }

        var source = Wrap($$"""
                [HotPath]
                public int Hot(int x) => {{hotBody}};

            {{members}}
            """);

        var diagnostics = await AnalyzeWithinCeilingAsync(source, TransitiveConfig);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task ManyHotMethods_2000_Terminates()
    {
        const int methods = 2000;

        // Even methods do not allocate; odd methods concatenate a string and report exactly one HPA005 each.
        var members = new StringBuilder();
        for (var i = 0; i < methods; i++)
        {
            members.AppendLine("    [HotPath]");
            members.AppendLine(i % 2 == 0
                ? $"    public int M{i}(int x) => x + {i};"
                : $"    public string M{i}(string a) => a + \"{i}\";");
        }

        var source = Wrap(members.ToString());

        var diagnostics = await AnalyzeWithinCeilingAsync(source);

        Assert.Equal(methods / 2, diagnostics.Length);
        Assert.All(diagnostics, d => Assert.Equal("HPA005", d.Id));
    }
}
