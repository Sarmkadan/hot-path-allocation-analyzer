using System.Collections.Immutable;
using System.Globalization;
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
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null,
        string fileName = "Test.cs") =>
        CreateDocumentCore(source, editorConfig, languageVersion, additionalSources, fileName, realAttributes: false);

    /// <summary>
    /// Like <see cref="CreateDocument(string, string?, LanguageVersion, IReadOnlyList{(string FileName, string Source)}?, string)"/>, but the
    /// attributes come from the real HotPathAllocation.Attributes assembly as a metadata reference (the shipping scenario) instead of
    /// the fake source in <see cref="Attributes"/>. Only <c>Test.cs</c> is added as source.
    /// </summary>
    public static Document CreateDocumentWithRealAttributes(string source, string? editorConfig = null) =>
        CreateDocumentCore(source, editorConfig, LanguageVersion.Latest, additionalSources: null, "Test.cs", realAttributes: true);

    private static Document CreateDocumentCore(
        string source,
        string? editorConfig,
        LanguageVersion languageVersion,
        IReadOnlyList<(string FileName, string Source)>? additionalSources,
        string fileName,
        bool realAttributes)
    {
        var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var references = realAttributes
            ? s_references.Add(MetadataReference.CreateFromFile(typeof(HotPathAllocation.HotPathAttribute).Assembly.Location))
            : s_references;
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
                metadataReferences: references));
        if (!realAttributes)
        {
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), "Attributes.cs", SourceText.From(Attributes), filePath: "/src/Attributes.cs");
        }

        var documentId = DocumentId.CreateNewId(projectId);
        solution = solution.AddDocument(documentId, fileName, SourceText.From(source), filePath: "/src/" + fileName);
        foreach (var (additionalName, additionalSource) in additionalSources ?? [])
        {
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), additionalName, SourceText.From(additionalSource), filePath: "/src/" + additionalName);
        }

        if (editorConfig is not null)
        {
            solution = solution.AddAnalyzerConfigDocument(
                DocumentId.CreateNewId(projectId), ".editorconfig", SourceText.From(editorConfig), filePath: "/src/.editorconfig");
        }

        return solution.GetDocument(documentId)!;
    }

    public static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(Document document) =>
        await GetDiagnosticsAsync(document, concurrent: true);

    /// <summary>
    /// Like <see cref="GetDiagnosticsAsync(Document)"/>, with Roslyn's concurrent analysis switched by <paramref name="concurrent"/>.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(Document document, bool concurrent)
    {
        var project = document.Project;
        var compilation = (await project.GetCompilationAsync())!;
        var compileErrors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(compileErrors.Count == 0, "Test source does not compile: " + string.Join(Environment.NewLine, compileErrors));

        var diagnostics = await RunAnalyzersAsync(document, AllocationAnalyzers(), concurrent);
        return diagnostics
            .Where(d => d.Location.SourceTree?.FilePath == document.FilePath)
            .OrderBy(d => d.Location.SourceSpan.Start)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToImmutableArray();
    }

    /// <summary>
    /// Runs <see cref="AllocationAnalyzer"/> on source that may not compile, as the IDE does while the user types.
    /// Returns every analyzer diagnostic without the file filter, but still fails when an analyzer threw.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAllowingCompileErrorsAsync(string source, string? editorConfig = null) =>
        await RunAnalyzersAsync(CreateDocument(source, editorConfig), AllocationAnalyzers());

    /// <summary>
    /// Runs <paramref name="analyzers"/> over the compilation of <paramref name="document"/> and returns all diagnostics.
    /// Fails when an analyzer threw: Roslyn reports such exceptions as AD0001 with <see cref="Location.None"/>, which
    /// callers that filter by file would drop silently.
    /// </summary>
    internal static async Task<ImmutableArray<Diagnostic>> RunAnalyzersAsync(
        Document document,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        bool concurrent = true)
    {
        var project = document.Project;
        var compilation = (await project.GetCompilationAsync())!;
        var options = new CompilationWithAnalyzersOptions(
            project.AnalyzerOptions,
            onAnalyzerException: null,
            concurrentAnalysis: concurrent,
            logAnalyzerExecutionTime: false);
        var withAnalyzers = compilation.WithAnalyzers(analyzers, options);
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();

        var crashes = diagnostics.Where(d => d.Id == "AD0001").ToList();
        Assert.True(
            crashes.Count == 0,
            "An analyzer threw an exception (AD0001): " + string.Join(Environment.NewLine, crashes.Select(d => d.GetMessage(CultureInfo.InvariantCulture))));
        return diagnostics;
    }

    private static ImmutableArray<DiagnosticAnalyzer> AllocationAnalyzers() =>
        ImmutableArray.Create<DiagnosticAnalyzer>(new AllocationAnalyzer());

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        string? editorConfig = null,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null,
        string fileName = "Test.cs") =>
        await GetDiagnosticsAsync(CreateDocument(source, editorConfig, languageVersion, additionalSources, fileName));

    /// <summary>
    /// Runs the analyzer on <paramref name="source"/> compiled against the real attributes assembly; see <see cref="CreateDocumentWithRealAttributes"/>.
    /// Fails when the source does not compile.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> AnalyzeWithRealAttributesAsync(string source, string? editorConfig = null) =>
        await GetDiagnosticsAsync(CreateDocumentWithRealAttributes(source, editorConfig));

    /// <summary>
    /// Returns the source text covered by <paramref name="d"/>, read from the tree the diagnostic points into.
    /// </summary>
    public static string SpanText(Diagnostic d) => d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan);

    public static async Task<string[]> IdsAsync(
        string source,
        string? editorConfig = null,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        IReadOnlyList<(string FileName, string Source)>? additionalSources = null,
        string fileName = "Test.cs") =>
        (await AnalyzeAsync(source, editorConfig, languageVersion, additionalSources, fileName)).Select(d => d.Id).ToArray();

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

    /// <summary>
    /// Runs the FixAll provider of <paramref name="fix"/> over <paramref name="source"/> with <paramref name="diagnosticId"/> as the only
    /// fixable diagnostic, applies the resulting action and returns the text of <c>Test.cs</c>, or null when no action is offered.
    /// Fails when the fixed source does not compile. Unlike <see cref="ApplyFixAsync"/>, every diagnostic in <paramref name="scope"/> is
    /// considered; the caller asserts how many remain.
    /// </summary>
    public static async Task<string?> ApplyFixAllAsync(
        CodeFixProvider fix,
        string source,
        string diagnosticId,
        FixAllScope scope = FixAllScope.Document,
        LanguageVersion version = LanguageVersion.Latest)
    {
        var document = CreateDocument(source, languageVersion: version);
        var before = await GetDiagnosticsAsync(document);
        Assert.Contains(before, d => d.Id == diagnosticId);

        var fixAll = fix.GetFixAllProvider();
        Assert.NotNull(fixAll);
        var context = new FixAllContext(
            document,
            fix,
            scope,
            fix.GetType().Name,
            new[] { diagnosticId },
            new HarnessDiagnosticProvider(document),
            CancellationToken.None);
        var action = await fixAll.GetFixAsync(context);
        if (action is null)
        {
            return null;
        }

        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var changed = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var fixedDocument = changed.GetDocument(document.Id)!;
        var fixedCompilation = (await fixedDocument.Project.GetCompilationAsync())!;
        var errors = fixedCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Fixed source does not compile: " + string.Join(Environment.NewLine, errors));

        var fixedFile = changed.Projects.SelectMany(p => p.Documents).Single(d => d.Name == "Test.cs");
        return (await fixedFile.GetTextAsync()).ToString();
    }

    /// <summary>
    /// Supplies the harness' own analyzer diagnostics to a FixAll context, so batch fixing sees exactly what <see cref="GetDiagnosticsAsync(Document)"/> sees.
    /// </summary>
    private sealed class HarnessDiagnosticProvider(Document document) : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document target, CancellationToken cancellationToken) =>
            await GetDiagnosticsAsync(target);

        public override async Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            await RunAnalyzersAsync(document, AllocationAnalyzers());

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            await RunAnalyzersAsync(document, AllocationAnalyzers());
    }

    public static CodeFixProvider StaticLambda { get; } = new StaticLambdaCodeFix();

    public static CodeFixProvider SpanOverload { get; } = new SpanOverloadCodeFix();

    public static CodeFixProvider GenericConstraint { get; } = new GenericConstraintCodeFix();
}
