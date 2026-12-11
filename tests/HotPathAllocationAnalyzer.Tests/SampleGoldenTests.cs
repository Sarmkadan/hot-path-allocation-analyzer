using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>Runs the analyzer over samples/AudioLoopSample/SampleProviders.cs, the file README.md points to.</summary>
public class SampleGoldenTests
{
    private const string EditorConfig = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        """;

    // Same line as the sample's first line, so reported line numbers match the file on disk.
    private const string ImplicitUsings = "using System; using System.Collections.Generic; using System.Linq; ";

    private static readonly string[] CleanTypes = ["SineProvider", "EffectChain", "SoftClip"];

    private static async Task<List<(Diagnostic Diagnostic, string Type, string? Method)>> AnalyzeSampleAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Samples", "SampleProviders.cs");
        var source = ImplicitUsings + File.ReadAllText(path);

        var diagnostics = await AnalyzeAsync(source, EditorConfig);
        return diagnostics.Select(d =>
        {
            var node = d.Location.SourceTree!.GetRoot().FindNode(d.Location.SourceSpan);
            return (d, node.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.Text ?? "<none>",
                node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.Text);
        }).ToList();
    }

    [Fact]
    public async Task Sample_CleanProviders_HaveNoDiagnostics()
    {
        var diagnostics = await AnalyzeSampleAsync();

        var inClean = diagnostics.Where(x => CleanTypes.Contains(x.Type)).Select(x => $"{x.Diagnostic.Id} in {x.Type}").ToList();
        Assert.Empty(inClean);
    }

    [Fact]
    public async Task Sample_NaiveMeterProvider_ReportsDocumentedRules()
    {
        var meter = (await AnalyzeSampleAsync()).Where(x => x.Type == "NaiveMeterProvider").ToList();

        var ids = meter.Select(x => x.Diagnostic.Id).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["HPA001", "HPA002", "HPA004", "HPA004", "HPA004", "HPA005", "HPA008"], ids);

        var hpa001 = Assert.Single(meter, x => x.Diagnostic.Id == "HPA001").Diagnostic;
        Assert.Contains("'threshold'", hpa001.GetMessage(CultureInfo.InvariantCulture));

        var hpa002 = Assert.Single(meter, x => x.Diagnostic.Id == "HPA002").Diagnostic;
        Assert.Equal(Descriptors.FixGenericConstraint, hpa002.Properties[Descriptors.FixKey]);

        var hpa008 = Assert.Single(meter, x => x.Diagnostic.Id == "HPA008").Diagnostic;
        Assert.Contains("NaiveMeterProvider.Log", hpa008.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("(boxing)", hpa008.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Sample_NoDiagnosticOutsideHotMembers()
    {
        var diagnostics = await AnalyzeSampleAsync();

        var outside = diagnostics.Where(x => x.Method != "Read").Select(x => $"{x.Diagnostic.Id} in {x.Type}.{x.Method ?? "<none>"}").ToList();
        Assert.Empty(outside);
    }
}
