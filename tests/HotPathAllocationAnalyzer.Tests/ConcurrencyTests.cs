using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Runs the transitive walker over a project where many hot methods share the same deep helper chain. The analyzer
/// runs callbacks concurrently, so the diagnostics must not depend on thread scheduling or on the order in which
/// the shared per-walker cache is filled.
/// </summary>
public class ConcurrencyTests
{
    private const string TransitiveConfig = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        hot_path_allocation.max_depth = 5
        """;

    /// <summary>Hot methods calling <c>Chain.H0</c>: H0 -> H6 is 7 hops, beyond the depth budget of 5.</summary>
    private const int ShallowCallerCount = 40;

    /// <summary>Hot methods calling <c>Chain.H3</c>: H3 -> H6 is 4 hops, within the depth budget of 5.</summary>
    private const int DeepCallerCount = 10;

    private const int RepeatedRuns = 20;

    [Fact]
    public async Task Concurrent_And_Sequential_ProduceSameDiagnostics()
    {
        var source = BuildSource();

        var concurrent = await SignatureAsync(source, concurrent: true);
        var sequential = await SignatureAsync(source, concurrent: false);

        Assert.NotEmpty(sequential);
        Assert.Equal(sequential, concurrent);
    }

    [Fact]
    public async Task Repeated_ConcurrentRuns_AreIdentical()
    {
        var source = BuildSource();

        var first = await SignatureAsync(source, concurrent: true);
        Assert.NotEmpty(first);

        for (var run = 1; run < RepeatedRuns; run++)
        {
            Assert.Equal(first, await SignatureAsync(source, concurrent: true));
        }
    }

    [Fact]
    public async Task DepthBudget_IsNotPoisonedByCache()
    {
        var diagnostics = await GetDiagnosticsAsync(CreateDocument(BuildSource(), TransitiveConfig));
        var transitive = diagnostics.Where(d => d.Id == Descriptors.TransitiveId).ToList();

        Assert.Equal(DeepCallerCount, transitive.Count);
        Assert.Equal(DeepCallerCount, transitive.Count(d => SpanText(d) == "Chain.H3()"));
        Assert.Equal(0, transitive.Count(d => SpanText(d) == "Chain.H0()"));
    }

    private static async Task<string[]> SignatureAsync(string source, bool concurrent)
    {
        var diagnostics = await GetDiagnosticsAsync(CreateDocument(source, TransitiveConfig), concurrent);
        return diagnostics
            .Select(d => $"{d.Id}|{d.Location.SourceSpan}|{d.GetMessage(CultureInfo.InvariantCulture)}")
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static string BuildSource()
    {
        var sb = new StringBuilder();
        sb.AppendLine("using HotPathAllocation;");
        sb.AppendLine();
        sb.AppendLine("public static class Chain");
        sb.AppendLine("{");
        for (var i = 0; i < 6; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"    public static void H{i}() => H{i + 1}();");
        }

        sb.AppendLine("    public static void H6() { object o = 1; }");
        sb.AppendLine("}");

        for (var i = 0; i < ShallowCallerCount; i++)
        {
            AppendHotClass(sb, $"C{i}", "Chain.H0()");
        }

        for (var i = 0; i < DeepCallerCount; i++)
        {
            AppendHotClass(sb, $"E{i}", "Chain.H3()");
        }

        return sb.ToString();
    }

    private static void AppendHotClass(StringBuilder sb, string name, string call)
    {
        sb.AppendLine(CultureInfo.InvariantCulture, $"public sealed class {name}");
        sb.AppendLine("{");
        sb.AppendLine("    [HotPath]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"    public void Run() => {call};");
        sb.AppendLine("}");
    }
}
