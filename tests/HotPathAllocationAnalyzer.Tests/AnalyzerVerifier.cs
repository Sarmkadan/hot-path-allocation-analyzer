using System.Collections.Immutable;
using HotPathAllocationAnalyzer.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// In-memory harness: builds an ad-hoc workspace project from source (plus optional .editorconfig),
/// runs <see cref="AllocationAnalyzer"/> and applies code fixes without touching the file system.
/// </summary>
internal static class AnalyzerVerifier
{
    public const string Attributes = """
        namespace HotPathAllocation
        {
            [System.AttributeUsage(System.AttributeTargets.All)]
            public sealed class HotPathAttribute : System.Attribute { }

            [System.AttributeUsage(System.AttributeTargets.All)]
            public sealed class NoAllocAttribute : System.Attribute { }
        }
        """;

    private static readonly ImmutableArray<MetadataReference> s_references =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "netstandard.dll" || Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray();

    public static Document CreateDocument(
        string source,
        string? editorConfig = null,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null)
    {
        var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var solution = workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(
                projectId,
                VersionStamp.Default,
                "Test",
                "Test",
                LanguageNames.CSharp,
                filePath: "/src/Test.csproj",
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
                parseOptions: new CSharpParseOptions(languageVersion),
                metadataReferences: s_references))
            .AddDocument(DocumentId.CreateNewId(projectId), "Attributes.cs", SourceText.From(Attributes), filePath: "/src/Attributes.cs");

        var documentId = DocumentId.CreateNewId(projectId);
        solution = solution.AddDocument(documentId, "Test.cs", SourceText.From(source), filePath: "/src/Test.cs");
        foreach (var (fileName, additionalSource) in additionalSources ?? [])
        {
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), fileName, SourceText.From(additionalSource), filePath: "/src/" + fileName);
        }

        if (editorConfig is not null)
        {
            solution = solution.AddAnalyzerConfigDocument(
                DocumentId.CreateNewId(projectId), ".editorconfig", SourceText.From(editorConfig), filePath: "/src/.editorconfig");
        }

        return solution.GetDocument(documentId)!;
    }

    public static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(Document document)
    {
        var project = document.Project;
        var compilation = (await project.GetCompilationAsync())!;
        var compileErrors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(compileErrors.Count == 0, "Test source does not compile: " + string.Join(Environment.NewLine, compileErrors));

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new AllocationAnalyzer());
        var withAnalyzers = compilation.WithAnalyzers(analyzers, project.AnalyzerOptions);
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        return diagnostics
            .Where(d => d.Location.SourceTree?.FilePath == document.FilePath)
            .OrderBy(d => d.Location.SourceSpan.Start)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToImmutableArray();
    }

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        string? editorConfig = null,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null) =>
        await GetDiagnosticsAsync(CreateDocument(source, editorConfig, languageVersion, additionalSources));

    public static async Task<string[]> IdsAsync(
        string source,
        string? editorConfig = null,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null) =>
        (await AnalyzeAsync(source, editorConfig, languageVersion, additionalSources)).Select(d => d.Id).ToArray();

    /// <summary>
    /// Applies the first code action offered by <paramref name="fix"/> for <paramref name="diagnosticId"/> and returns the text of
    /// <paramref name="fixedFileName"/> after the fix, or null when no action is offered.
    /// </summary>
    public static async Task<string?> ApplyFixAsync(
        CodeFixProvider fix,
        string source,
        string diagnosticId,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null,
        string fixedFileName = "Test.cs")
    {
        var document = CreateDocument(source, languageVersion: languageVersion, additionalSources: additionalSources);
        var before = await GetDiagnosticsAsync(document);
        var diagnostic = before.FirstOrDefault(d => d.Id == diagnosticId);
        Assert.NotNull(diagnostic);

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None);
        await fix.RegisterCodeFixesAsync(context);
        if (actions.Count == 0)
        {
            return null;
        }

        var operations = await actions[0].GetOperationsAsync(CancellationToken.None);
        var changed = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var fixedDocument = changed.GetDocument(document.Id)!;
        var fixedCompilation = (await fixedDocument.Project.GetCompilationAsync())!;
        var errors = fixedCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Fixed source does not compile: " + string.Join(Environment.NewLine, errors));

        var remaining = await GetDiagnosticsAsync(fixedDocument);
        Assert.True(
            remaining.Count(d => d.Id == diagnosticId) < before.Count(d => d.Id == diagnosticId),
            "Code fix did not remove the diagnostic: " + string.Join(Environment.NewLine, remaining));

        var fixedFile = changed.Projects.SelectMany(p => p.Documents).Single(d => d.Name == fixedFileName);
        return (await fixedFile.GetTextAsync()).ToString();
    }

    public static CodeFixProvider StaticLambda { get; } = new StaticLambdaCodeFix();

    public static CodeFixProvider SpanOverload { get; } = new SpanOverloadCodeFix();

    public static CodeFixProvider GenericConstraint { get; } = new GenericConstraintCodeFix();
}
